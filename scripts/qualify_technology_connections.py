"""Qualify drive <-> technology-object connection editing (#361) natively in one owned scratch project.

Fixture: the standard scratch project plus a CPU 1511T-1 PN station (the newest catalog entry; a T-CPU positioning axis has
four sensor interfaces, a CPU 1511-1 PN one only), a compiled virtual axis, one TM PosInput 2 V2.0 with channels 0 and 1 in
MotionControl mode, and one SINAMICS G120C PN with a /<firmware> suffix on the T-CPU's IO system. Copy-aware: the drive is
copied twice with hardware_copy_device and the positioning axis twice with to_copy, and the copies are then connected.

Cases:
- prepare-only refusals: 17 rows, one slot twice, two actors on one drive telegram (DuplicateWriter), a safety telegram,
  sensorIndex 4 (SensorIndexOutOfRange), sensorActivation false with a target;
- one array change connecting the actors of all three axes to the three drives' main telegrams and two encoders of the first axis
  to the TM channels with sensorActivation and sensorChannel, read back through technology_read;
- the connection catalog agrees with technology_read before and after, and its reverse index maps every drive telegram to the
  actor connected by exact address;
- an array change with a torque slot on a drive telegram: the native boundary of the G120C, recorded with the per-slot progress
  readback, then change_restore;
- a writer duplicate (DuplicateWriter); a swap of two actors refused without replaceConnected (ConnectedSlotNotAcknowledged naming
  the previous target) and applied with it;
- sensorActivation false on a connected encoder disconnects it and reads Existent false back;
- AllowAllModules from an encoder slot to the TM (not a drive): the compatibilityUnverified warning in preview and receipt;
- a channel-only row (sensorChannel 2) on a TM encoder, whatever Siemens' compile decides.
"""
from __future__ import annotations

import argparse
import re
from pathlib import Path

import hardware_paths
from library_native_harness import Harness, require
from qualify_drives import DEVICE, handle, outcome
from qualify_motion_connections import AXIS, DRIVE_ADDRESS, IO_SYSTEM, SUBNET, TM, Run
from qualify_technology_copy import add_drive

CH = {"channelType": "Technology", "channelIoType": "Complex"}
LIMITATIONS = [
    "One owned scratch project with a CPU 1511T-1 PN (newest catalog entry), TO_PositioningAxis 10.0 (unprofiled on this CPU, created with "
    "unprofiledAcknowledged), one TM PosInput 2 V2.0 and three SINAMICS G120C PN (one added, two copied); other CPUs, TO versions, drives, "
    "telegrams and modules are not exercised.",
    "Outcomes are what V21 does on this fixture; a boundary recorded here is Siemens' refusal on this fixture, not proof elsewhere.",
    "The catalog matches drive telegram addresses exactly; it is observation, not proof of electrical compatibility.",
    "Engineering only; nothing is downloaded and no axis moves.",
]


def version_key(identifier):
    return [int(x) for x in re.findall(r"\d+", identifier.rsplit("/", 1)[-1])]


class Connections:
    def __init__(self, h):
        self.h, self.run = h, Run(h)
        h.report.update(catalogs={}, arrays={}, readbacks={})

    def read(self, path):
        return self.h.tool("technology_read", {"plcPath": self.run.plc, "technologyPath": path, "maxItems": 2000})

    def rows(self, path):
        """technology_read connection rows of one object as slot -> (connected, inputBits, outputBits)."""
        result = {}
        for row in self.read(path)["hardwareConnections"]:
            attributes = {a["name"]: a.get("value") for a in row.get("attributes") or []}
            slot = row["role"] if row["role"] != "sensor" else "sensor[%s]" % row["observationPath"].rsplit("/", 1)[-1]
            def field(name, attribute):  # a field rendered as null is absent; the attribute row decides
                return row[name] if row.get(name) is not None else attributes.get(attribute)
            observed = row.get("status") in ("observed", "incomplete")
            connected = field("isConnected", "IsConnected") if observed else None
            result[slot] = (connected if isinstance(connected, bool) else None,) + tuple(
                v if isinstance(v, int) and not isinstance(v, bool) else None for v in (field("inputAddress", "InputAddress"), field("outputAddress", "OutputAddress")))
        return result

    def parameters(self, path, names):
        rows = self.h.tool("technology_read", {"plcPath": self.run.plc, "technologyPath": path, "maxItems": 2000, "parameterPrefix": "Sensor"})["parameters"]
        return {r["name"]: r.get("value") for r in rows if r["name"] in names}

    def catalog(self, label, axes):
        """technology_connection_catalog against technology_read of every axis; returns the reverse index as telegram -> slots."""
        def check():
            catalog = self.h.tool("technology_connection_catalog", {"plcPath": self.run.plc, "maxItems": 2000})
            require(catalog["drives"]["status"] in ("observed", "incomplete"), "The drive scan is unavailable: %s" % catalog["drives"])
            for path in axes:
                expected = self.rows(path)
                observed = {r["slot"]: (r["connected"], r["inputAddressBits"], r["outputAddressBits"]) for r in catalog["slots"] if r["technologyPath"] == path and r.get("role")}
                require(observed == expected, "The catalog disagrees with technology_read for %s: %s vs %s" % (path, observed, expected))
            index = {"%s|%s" % (t["hardwarePath"], t["telegramId"]): sorted("%s|%s" % (s["technologyPath"].rsplit("/", 1)[-1], s["slot"]) for s in t["slots"]) for t in catalog["driveIndex"]}
            states = sorted({r["state"] for r in catalog["slots"]})
            return {"slots": len(catalog["slots"]), "states": states, "driveIndex": index, "drives": catalog["drives"],
                    "rows": [{k: r.get(k) for k in ("technologyObject", "slot", "state", "connected", "inputAddressBits", "outputAddressBits", "driveMatch")} for r in catalog["slots"]]}
        result = self.h.stage("catalog " + label, check)
        self.h.report["catalogs"][label] = result
        return result

    def refuse(self, label, payload, code, text=None):
        def check():
            before = {path: self.rows(path) for path in self.axes}
            error = self.h.call_error("change_prepare", {"kind": "to_connect", "payload": payload, "plcPath": self.run.plc})
            require(error.get("code") == code, "Expected %s, observed %s: %s" % (code, error.get("code"), error.get("message")))
            require(text is None or text in (error.get("message") or ""), "The refusal does not name %r: %s" % (text, error.get("message")))
            require({path: self.rows(path) for path in self.axes} == before, "The refused preparation changed a connection")
            return {"code": error["code"], "message": error.get("message"), "details": error.get("details")}
        self.h.report["refusals"][label] = self.h.stage("refuse " + label, check)

    def change(self, label, payload):
        """Prepare and apply one to_connect; keep its preview plan, warnings and receipt readbacks; a failed apply is restored."""
        h = self.h
        def run():
            error, prepared = outcome(h, "change_prepare", {"kind": "to_connect", "payload": payload, "plcPath": self.run.plc})
            if error:
                return {"outcome": "refusedAtPrepare", "error": {k: error.get(k) for k in ("code", "message", "details")}}
            preview = prepared["preview"]
            record = {"plan": preview.get("connectionPlan"), "warnings": preview.get("warnings"), "replacesConnection": preview.get("replacesConnection")}
            error, applied = outcome(h, "change_apply", {**h.apply_args(prepared), "compile": True, "save": True})
            status = h.tool("change_status", {"changeId": prepared["changeId"]})
            record["readbacks"] = [r for r in status.get("readbacks") or [] if str(r.get("role", "")).startswith("technology-connection")]
            if error:
                if h.unresolved_admissions():
                    h.reconcile_admission("release the failed " + label)
                restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
                record.update(outcome="failedAtApply", error={k: error.get(k) for k in ("code", "message", "details")}, state=status["state"], restored=restored["state"])
                return record
            require(status["state"] == "applied", "change_status is %s" % status["state"])
            record.update(outcome="applied", changeId=prepared["changeId"], stages=applied["stages"], warningsInReceipt=applied.get("warnings"),
                          notCompiled=[row.get("targetPath") for row in (applied.get("compile") or {}).get("notCompiled") or []])
            return record
        result = h.stage(label, run)
        h.report["arrays"][label] = result
        return result


def body(h):
    c = Connections(h)
    run = c.run
    h.owned_scratch("technology connections 361")
    run.base = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]

    # A T-CPU station: four sensor interfaces per positioning axis.
    entries = h.tool("hardware_catalog_search", {"filter": "1511T", "maxItems": 200})["entries"]
    cpus = sorted((e for e in entries if "/" in e["typeIdentifier"] and "1511T-1 PN" in (e.get("typeName") or "")), key=lambda e: version_key(e["typeIdentifier"]))
    require(cpus, "No CPU 1511T-1 PN with a firmware suffix in the installed catalog")
    h.report["cpu"] = {k: cpus[-1].get(k) for k in ("typeIdentifier", "typeName")}
    station = run.base + "TStation"
    added = run.change("add the T-CPU", "hardware_add", {"typeIdentifier": cpus[-1]["typeIdentifier"], "deviceName": "TStation", "itemName": "TPlc",
                                                         "configureScratchSecurity": True}, plc=False)
    require(added["outcome"] == "applied", "The T-CPU was not added: %s" % added)
    run.plc = next(p["path"] for p in h.tool("project_inventory", {"maxItems": 1000})["plcs"] if "/devices/TStation/" in p["path"])

    def create(name, parameters=None):
        result = run.change("create " + name, "to_create", {"name": name, "typeIdentifier": AXIS[0], "version": AXIS[1], "unprofiledAcknowledged": True,
                                                            **({"parameters": parameters} if parameters else {})}, compile=parameters is not None)
        require(result["outcome"] == "applied", "%s was not created: %s" % (name, result))
    create("CnVirtual", {"VirtualAxis.Mode": 1})  # The first motion object must compile (MC_Servo, MC_Interpolator).

    run.rail = hardware_paths.root_rack(run.items(station), station, exclude=(station + "/items/TPlc",))
    plugged = run.change("plug the TM PosInput 2", "hardware_plug", {"hardwarePath": run.rail, "typeIdentifier": TM, "name": "CnEnc", "positionNumber": 2}, plc=False)
    require(plugged["outcome"] == "applied", "The TM was not plugged: %s" % plugged)
    items = run.items(station + "/items/CnEnc")
    owners = {}
    for number in (0, 1):
        found = [p for p, row in items.items() if any((ch["type"], ch["ioType"], ch["number"]) == ("Technology", "Complex", number) for ch in row["channels"])]
        require(len(found) == 1, "Expected one owner of TM channel %d: %s" % (number, found))
        channel = next(ch for ch in items[found[0]]["channels"] if (ch["type"], ch["ioType"], ch["number"]) == ("Technology", "Complex", number))
        mode = next(v["value"] for v in next(a for a in channel["attributes"] if a["name"] == "OperatingMode")["nativeEnumValues"] if v["name"] == "MotionControl")
        result = run.change("TM channel %d MotionControl" % number, "hardware_channel_attributes", {"hardwarePath": found[0], **CH, "channelNumber": number,
                                                                                                 "attributes": {"OperatingMode": mode}}, plc=False)
        require(result["outcome"] == "applied", "TM channel %d was not set: %s" % (number, result))
        owners[number] = found[0]
    h.report["tmChannelOwners"] = owners

    add_drive(h)
    drive = run.base + DEVICE
    rows = {**run.items(station), **run.items(drive)}
    controller = next(p for p, row in rows.items() if p.startswith(station + "/") and (row.get("network") or {}).get("ioControllers"))
    connector = next(p for p, row in rows.items() if p.startswith(drive + "/") and (row.get("network") or {}).get("ioConnectors"))
    node = lambda path: rows[path]["network"]["nodes"][0]["name"]
    for label, kind, payload in (("CPU on the subnet", "network_configure", {"hardwarePath": controller, "nodeName": node(controller), "subnetName": SUBNET}),
                                 ("drive on the subnet", "network_configure", {"hardwarePath": connector, "nodeName": node(connector), "subnetName": SUBNET, "attributes": {"Address": DRIVE_ADDRESS}}),
                                 ("drive on the IO system", "network_io_assign", {"hardwarePath": connector, "connectorIndex": 0, "controllerHardwarePath": controller, "controllerIndex": 0, "createIoSystemName": IO_SYSTEM})):
        result = run.change(label, kind, payload, plc=kind == "network_io_assign")
        require(result["outcome"] == "applied", "%s failed: %s" % (label, result))

    # Copy-aware fixture: two copies of the drive, made before any real axis exists (an unconnected axis fails every PLC compile).
    copies = [{"name": "CnDrive_%d" % n, "headModuleName": "CnDriveItem_%d" % n, "ipAddress": "192.168.0.%d" % (20 + n), "subnetName": SUBNET, "ioSystemName": IO_SYSTEM} for n in (2, 3)]
    copied = run.change("copy the drive twice", "hardware_copy_device", {"sourceHardwarePath": drive, "copies": copies})
    require(copied["outcome"] == "applied", "hardware_copy_device failed: %s" % copied)
    drives = {}
    heads = {drive: drive + "/items/" + DEVICE + "Item", **{run.base + "CnDrive_%d" % n: run.base + "CnDrive_%d/items/CnDriveItem_%d" % (n, n) for n in (2, 3)}}
    for path, item in heads.items():
        found = h.stage("drive_observe " + path.rsplit("/", 1)[-1], lambda item=item: h.tool("drive_observe", {"hardwarePath": item, "parameterNumbers": [922], "maxItems": 2000})["drives"])
        found = [d for d in found if (d["hardwarePath"] + "/").startswith(path + "/")]
        require(len(found) == 1 and found[0]["driveObjects"], "drive_observe of %s found %d drives" % (path, len(found)))
        drives[path] = {"hardwarePath": found[0]["hardwarePath"], **handle(found[0]["driveObjects"][0])}
    h.report["drives"] = drives
    d1, d2, d3 = (drives[p] for p in (drive, run.base + "CnDrive_2", run.base + "CnDrive_3"))
    main = lambda d: {**d, "telegramType": "MainTelegram"}

    # Copy-aware axes: one created, two copied (unconnected, so compile=false).
    create("CnAxis_1")
    a1 = run.to("CnAxis_1")
    copied = run.change("copy CnAxis_1 twice", "to_copy", {"technologyPath": a1, "copies": [{"name": "CnAxis_2"}, {"name": "CnAxis_3"}]}, compile=False)
    require(copied["outcome"] == "applied", "to_copy failed: %s" % copied)
    a2, a3 = run.to("CnAxis_2"), run.to("CnAxis_3")
    c.axes = [a1, a2, a3]
    h.report["parametersBefore"] = c.parameters(a1, {"Sensor[%d].%s" % (n, p) for n in (1, 2, 3, 4) for p in ("Existent", "Interface.Number")})
    before = c.catalog("before", c.axes)
    require(all(r["state"] in ("unconnected", "notExposed") for r in before["rows"] if r["technologyObject"].startswith("CnAxis")), "An axis is connected before the test")

    # Prepare-only refusals.
    c.refuse("17 rows", {"technologyPath": a1, "connections": [{"role": "actor", **main(d1)}] * 17}, "InvalidRequest", "1 to 16")
    c.refuse("one slot twice", {"technologyPath": a1, "connections": [{"role": "actor", **main(d1)}, {"role": "actor", **main(d2)}]}, "InvalidRequest", "connections[0] and connections[1]")
    c.refuse("two actors on one telegram", {"connections": [{"technologyPath": a1, "role": "actor", **main(d1)}, {"technologyPath": a2, "role": "actor", **main(d1)}]}, "DuplicateWriter")
    c.refuse("a safety telegram", {"technologyPath": a1, "role": "actor", **d1, "telegramType": "SafetyTelegram"}, "SafetyBoundary")
    c.refuse("sensorIndex 4 of four sensors", {"technologyPath": a1, "role": "sensor", "sensorIndex": 4, "hardwarePath": owners[0], **CH, "channelNumber": 0}, "SensorIndexOutOfRange")
    c.refuse("sensorActivation false with a target", {"technologyPath": a1, "role": "sensor", "sensorIndex": 1, "sensorActivation": False, "hardwarePath": owners[1], **CH, "channelNumber": 1}, "InvalidRequest")

    # Scenarios 1 and 2: three axes and two encoders with activation and channel in one change, the first PLC compile of the axes.
    rows_b = [{"technologyPath": a1, "role": "actor", **main(d1)}, {"technologyPath": a2, "role": "actor", **main(d2)}, {"technologyPath": a3, "role": "actor", **main(d3)},
              {"technologyPath": a1, "role": "sensor", "sensorIndex": 0, "hardwarePath": owners[0], **CH, "channelNumber": 0, "sensorActivation": True, "sensorChannel": 1},
              {"technologyPath": a1, "role": "sensor", "sensorIndex": 1, "hardwarePath": owners[1], **CH, "channelNumber": 1, "sensorActivation": True, "sensorChannel": 1}]
    b = c.change("three axes and two encoders in one change", {"connections": rows_b})
    require(b["outcome"] == "applied", "The array change was not applied: %s" % b)
    readback = next(r for r in b["readbacks"] if r["role"] == "technology-connection-readback")
    require(len(readback["slots"]) == 5 and all(s["verified"] for s in readback["slots"]), "Not every slot verified: %s" % readback)
    after_b = {p: c.rows(p) for p in c.axes}
    require(all(after_b[p]["actor"][0] is True for p in c.axes) and after_b[a1]["sensor[0]"][0] is True and after_b[a1]["sensor[1]"][0] is True,
            "technology_read does not show the five connections: %s" % after_b)
    existent = c.parameters(a1, {"Sensor[1].Existent", "Sensor[2].Existent", "Sensor[1].Interface.Number", "Sensor[2].Interface.Number"})
    require(existent["Sensor[2].Existent"] is True and existent["Sensor[1].Existent"] is True, "Existent does not read back true: %s" % existent)
    h.report["readbacks"]["afterArray"] = {"rows": {p.rsplit("/", 1)[-1]: v for p, v in after_b.items()}, "parameters": existent}
    cat = c.catalog("after the array change", c.axes)
    for d, axis in ((d1, "CnAxis_1"), (d2, "CnAxis_2"), (d3, "CnAxis_3")):
        key = "%s|MainTelegram" % d["hardwarePath"]
        require(cat["driveIndex"].get(key) == ["%s|actor" % axis], "The reverse index of %s is %s" % (key, cat["driveIndex"].get(key)))

    # Torque on a drive telegram in one change with an activation row: Siemens' boundary on this fixture, with the per-slot progress.
    torque = c.change("torque on the main telegram beside an activation", {"connections": [
        {"technologyPath": a3, "role": "sensor", "sensorIndex": 2, "sensorActivation": True},
        {"technologyPath": a3, "role": "torque", **main(d3), "connectOption": "AllowAllModules"}]})
    if torque["outcome"] == "failedAtApply":
        require(torque["restored"] == "restored", "The failed torque change was not restored: %s" % torque)
        after_restore = c.parameters(a3, {"Sensor[3].Existent"})
        require(after_restore["Sensor[3].Existent"] is False, "Sensor[3].Existent is not restored: %s" % after_restore)
        torque["afterRestore"] = after_restore
    require({p: c.rows(p) for p in c.axes} == after_b or torque["outcome"] == "applied", "The torque attempt left other connections changed")

    # Scenario 4: duplicate writer; a swap refused without and applied with replaceConnected.
    c.refuse("an actor onto a telegram another actor writes", {"technologyPath": a2, "role": "actor", **main(d1), "replaceConnected": True}, "DuplicateWriter", "CnAxis_1")
    swap = [{"technologyPath": a2, "role": "actor", **main(d3)}, {"technologyPath": a3, "role": "actor", **main(d2)}]
    c.refuse("a swap without replaceConnected", {"connections": swap}, "ConnectedSlotNotAcknowledged", "input/output bits")
    c.refuse("the same target again", {"technologyPath": a1, "role": "actor", **main(d1)}, "InvalidRequest", "nothing would change")
    swapped = c.change("swap two actors with replaceConnected", {"connections": [{**row, "replaceConnected": True} for row in swap]})
    require(swapped["outcome"] == "applied", "The swap was not applied: %s" % swapped)
    require([r["action"] for r in swapped["plan"]["rows"]] == ["replace", "replace"] and all(r["replaces"] for r in swapped["plan"]["rows"]),
            "The swap preview does not name the replaced targets: %s" % swapped["plan"])
    cat = c.catalog("after the swap", c.axes)
    require(cat["driveIndex"]["%s|MainTelegram" % d2["hardwarePath"]] == ["CnAxis_3|actor"] and cat["driveIndex"]["%s|MainTelegram" % d3["hardwarePath"]] == ["CnAxis_2|actor"],
            "The reverse index does not show the swap: %s" % cat["driveIndex"])

    # Scenario 3: sensorActivation false disconnects (single-slot form).
    channel1 = c.rows(a1)["sensor[1]"]
    h.report["readbacks"]["tmChannel1Bits"] = channel1
    off = c.change("sensorActivation false on a connected encoder", {"technologyPath": a1, "role": "sensor", "sensorIndex": 1, "sensorActivation": False})
    require(off["outcome"] == "applied", "The switch-off was not applied: %s" % off)
    require(c.rows(a1)["sensor[1]"][0] is False, "sensor[1] is still connected")
    require(c.parameters(a1, {"Sensor[2].Existent"})["Sensor[2].Existent"] is False, "Sensor[2].Existent does not read back false")

    # Scenario 6: AllowAllModules from an encoder of the second axis to the TM module (not a drive).
    allow = c.change("AllowAllModules to the TM module", {"technologyPath": a2, "role": "sensor", "sensorIndex": 0, "inputHardwarePath": owners[1], "outputHardwarePath": owners[1],
                                                          "connectOption": "AllowAllModules", "sensorActivation": True})
    if allow["outcome"] != "applied" and isinstance(channel1[1], int) and channel1[1] >= 0:
        allow = c.change("AllowAllModules to the TM channel addresses", {"technologyPath": a2, "role": "sensor", "sensorIndex": 0, "inputAddress": channel1[1], "outputAddress": channel1[2],
                                                                         "connectOption": "AllowAllModules", "sensorActivation": True})
    if allow["outcome"] != "refusedAtPrepare":
        require(any("compatibilityUnverified" in w for w in allow["warnings"]), "The preview lacks the compatibility warning: %s" % allow["warnings"])
        require(allow["plan"]["rows"][0]["compatibility"]["status"] == "compatibilityUnverified", "The preview row lacks the compatibility record")
    if allow["outcome"] == "applied":
        receipt = next(r for r in allow["readbacks"] if r["role"] == "technology-connection-readback")
        require(receipt["compatibilityWarnings"] and receipt["compatibilityWarnings"][0]["status"] == "compatibilityUnverified", "The receipt lacks the warning: %s" % receipt)

    # A channel-only row: Sensor[1].Interface.Number 2 on a TM encoder.
    c.change("sensorChannel 2 on a TM encoder", {"technologyPath": a1, "role": "sensor", "sensorIndex": 0, "sensorChannel": 2})
    c.catalog("final", c.axes)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "tc_", "#361 to_connect connection sets and technology_connection_catalog on a CPU 1511T-1 PN", LIMITATIONS, []).run(body)
