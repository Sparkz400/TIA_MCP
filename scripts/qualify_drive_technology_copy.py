"""Qualify drive_copy_with_technology_objects (#371) natively in one owned scratch project.

Fixture (as qualify_technology_connections.py): the standard scratch project plus a CPU 1511T-1 PN station (newest catalog
entry), a compiled virtual axis, two TM PosInput 2 V2.0 with both channels in MotionControl mode, and one SINAMICS G120C PN
with a /<firmware> suffix on the T-CPU's IO system, copied once with hardware_copy_device to a second drive (DtOther).
DtPosAxis (TO_PositioningAxis 10.0) has its actor on the source drive's main telegram and its first encoder on TM 1 channel 0
with sensorActivation and sensorChannel. DtShared has its actor on DtOther's main telegram and, where V21 accepts it, its first
encoder on the source drive's telegram addresses (AllowAllModules): a technology object shared by two drives. V21 refuses that
on the G120C (telegram 1 has no encoder data); DtShared then gets its encoder on TM 1 channel 1 and the shared cases are skipped.

Cases:
- prepare-only refusals that change nothing: no connection target for the TM encoder (NoAssociatedTechnologyObjects naming
  connectionTargetRequired), a target for one copy only (ConnectionTargetRequired), the shared object named without
  includeSharedTo and includeSharedTo without a mapping (SharedTechnologyObjectNotMapped), an object not connected to the drive
  (TechnologyObjectNotAssociated), an explicit row for a slot that is rebound automatically (InvalidRequest);
- N=2: one change copies the drive twice with DtPosAxis, the shared object skipped and reported; each copy's actor is bound to
  its own drive's main telegram by exact address (technology_connection_catalog reverse index), its encoder to its own TM channel
  with Sensor[1].Existent and Sensor[1].Interface.Number equal to the source's; the sources are unchanged; compile is clean;
- an injected failure: a second change whose second copy names a torque row on its drive's main telegram (refused by V21 on the
  G120C): DriveTechnologyCopyIncomplete with per-copy progress, then change_restore back to the checkpoint;
- the shared object copied with includeSharedTo and an explicit sharedToTargetCopy: the copy keeps the source drive's slot and
  loses the other drive's; its outcome (including Siemens' compile of an axis without actor) is recorded.
A safety technology object cannot be created on this fixture; the safety skip is covered offline only.
"""
from __future__ import annotations

import argparse
from pathlib import Path

import hardware_paths
from compilation_evidence import require_clean_compile
from library_native_harness import Harness, require
from qualify_drives import DEVICE, handle, outcome
from qualify_hardware_changes import devices
from qualify_motion_connections import AXIS, DRIVE_ADDRESS, IO_SYSTEM, SUBNET, TM
from qualify_technology_connections import CH, Connections, version_key
from qualify_technology_copy import add_drive

KIND = "drive_copy_with_technology_objects"
SENSORS = ["Sensor[%d].%s" % (n, p) for n in (1, 2, 3, 4) for p in ("Existent", "Interface.Number")]
LIMITATIONS = [
    "One owned scratch project with a CPU 1511T-1 PN (newest catalog entry), TO_PositioningAxis 10.0 (unprofiled on this CPU, created with "
    "unprofiledAcknowledged), two TM PosInput 2 V2.0 and SINAMICS G120C PN drives (one added, the others copied); other CPUs, TO types and "
    "versions, drives, telegrams and modules are not exercised.",
    "The G120C main telegram carries no encoder, so the copied encoders are bound to TM channels by explicit rows; an encoder on a drive "
    "telegram is rebound by the same rule (exact address) but is covered offline only.",
    "A safety technology object cannot be created on this fixture; its skip is covered offline only.",
    "Outcomes are what V21 does on this fixture; a boundary recorded here is Siemens' refusal on this fixture, not proof elsewhere.",
    "Engineering only; nothing is downloaded and no axis moves; the drives are never compiled.",
]


def body(h):
    c = Connections(h)
    run = c.run
    h.report.update(fixture={}, plans={}, runs={})
    h.owned_scratch("drive technology copy 371")
    run.base = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]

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
    create("DtVirtual", {"VirtualAxis.Mode": 1})  # The first motion object must compile (MC_Servo, MC_Interpolator).

    run.rail = hardware_paths.root_rack(run.items(station), station, exclude=(station + "/items/TPlc",))
    owners = {}
    for module, position in (("DtEnc1", 2), ("DtEnc2", 3)):
        plugged = run.change("plug " + module, "hardware_plug", {"hardwarePath": run.rail, "typeIdentifier": TM, "name": module, "positionNumber": position}, plc=False)
        require(plugged["outcome"] == "applied", "%s was not plugged: %s" % (module, plugged))
        items = run.items(station + "/items/" + module)
        for number in (0, 1):
            found = [p for p, row in items.items() if any((ch["type"], ch["ioType"], ch["number"]) == ("Technology", "Complex", number) for ch in row["channels"])]
            require(len(found) == 1, "Expected one owner of %s channel %d: %s" % (module, number, found))
            channel = next(ch for ch in items[found[0]]["channels"] if (ch["type"], ch["ioType"], ch["number"]) == ("Technology", "Complex", number))
            mode = next(v["value"] for v in next(a for a in channel["attributes"] if a["name"] == "OperatingMode")["nativeEnumValues"] if v["name"] == "MotionControl")
            result = run.change("%s channel %d MotionControl" % (module, number), "hardware_channel_attributes",
                                {"hardwarePath": found[0], **CH, "channelNumber": number, "attributes": {"OperatingMode": mode}}, plc=False)
            require(result["outcome"] == "applied", "%s channel %d was not set: %s" % (module, number, result))
            owners[(module, number)] = found[0]
    h.report["fixture"]["tmChannelOwners"] = {"%s/%d" % key: value for key, value in owners.items()}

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
    other = run.base + "DtOther"
    copied = run.change("copy the drive as DtOther", "hardware_copy_device", {"sourceHardwarePath": drive, "copies": [
        {"name": "DtOther", "headModuleName": "DtOtherItem", "ipAddress": "192.168.0.21", "subnetName": SUBNET, "ioSystemName": IO_SYSTEM}]})
    require(copied["outcome"] == "applied", "hardware_copy_device failed: %s" % copied)

    def drive_handle(path, item):
        found = h.stage("drive_observe " + path.rsplit("/", 1)[-1], lambda: h.tool("drive_observe", {"hardwarePath": item, "parameterNumbers": [922], "maxItems": 2000})["drives"])
        found = [d for d in found if (d["hardwarePath"] + "/").startswith(path + "/")]
        require(len(found) == 1 and found[0]["driveObjects"], "drive_observe of %s found %d drives" % (path, len(found)))
        return {"hardwarePath": found[0]["hardwarePath"], **handle(found[0]["driveObjects"][0])}
    source_head = drive + "/items/" + DEVICE + "Item"
    d_source, d_other = drive_handle(drive, source_head), drive_handle(other, other + "/items/DtOtherItem")
    h.report["fixture"]["drives"] = {"source": d_source, "other": d_other, "typeIdentifier": (h.report.get("drive") or {}).get("typeIdentifier")}
    main = lambda d: {**d, "telegramType": "MainTelegram"}

    # The source axis: actor on the source drive, first encoder on TM 1 channel 0 with activation and channel.
    create("DtPosAxis")
    pos, virtual = run.to("DtPosAxis"), run.to("DtVirtual")
    connected = c.change("connect DtPosAxis", {"connections": [
        {"technologyPath": pos, "role": "actor", **main(d_source)},
        {"technologyPath": pos, "role": "sensor", "sensorIndex": 0, "hardwarePath": owners[("DtEnc1", 0)], **CH, "channelNumber": 0, "sensorActivation": True, "sensorChannel": 1}]})
    require(connected["outcome"] == "applied", "DtPosAxis was not connected: %s" % connected)
    actor = c.rows(pos)["actor"]
    require(actor[0] is True and isinstance(actor[1], int) and isinstance(actor[2], int), "DtPosAxis's actor has no addresses: %s" % (actor,))

    # The shared object: actor on DtOther, first encoder on the source drive's telegram addresses (AllowAllModules).
    create("DtShared")
    shared = run.to("DtShared")
    attempt = c.change("connect DtShared to both drives", {"connections": [
        {"technologyPath": shared, "role": "actor", **main(d_other)},
        {"technologyPath": shared, "role": "sensor", "sensorIndex": 0, "inputAddress": actor[1], "outputAddress": actor[2], "connectOption": "AllowAllModules", "sensorActivation": True}]})
    mode = "shared"
    if attempt["outcome"] != "applied":
        mode = "otherDriveOnly"
        # V21 refused the encoder on the source drive's telegram addresses; DtShared then reads its encoder from TM 1 channel 1,
        # so it compiles and belongs to DtOther only.
        fallback = c.change("connect DtShared to DtOther only", {"connections": [
            {"technologyPath": shared, "role": "actor", **main(d_other)},
            {"technologyPath": shared, "role": "sensor", "sensorIndex": 0, "hardwarePath": owners[("DtEnc1", 1)], **CH, "channelNumber": 1, "sensorActivation": True}]})
        require(fallback["outcome"] == "applied", "DtShared could not be connected: %s" % fallback)
    h.report["fixture"]["sharedMode"] = mode
    axes = [pos, shared, virtual]

    def snapshot():
        state = {"devices": sorted(k for k in devices(h.tool) if "/devices/" in k)}
        objects = h.tool("technology_connection_catalog", {"plcPath": run.plc, "maxItems": 2000})
        state["objects"] = sorted({r["technologyPath"] for r in objects["slots"]})
        state["slots"] = sorted((r["technologyPath"], r["slot"], r.get("connected"), r.get("inputAddressBits"), r.get("outputAddressBits")) for r in objects["slots"])
        state["parameters"] = {p: c.parameters(p, SENSORS) for p in (pos, shared)}
        return state

    base = h.stage("state before", snapshot)
    h.report["fixture"]["catalogBefore"] = c.catalog("before", axes)

    def copy(n):
        return {"name": "DtDrive_%d" % n, "headModuleName": "DtDriveItem_%d" % n, "ipAddress": "192.168.0.%d" % (30 + n), "subnetName": SUBNET, "ioSystemName": IO_SYSTEM}

    def sensor(module, number):
        return {"technologyPath": pos, "role": "sensor", "sensorIndex": 0, "hardwarePath": owners[(module, number)], **CH, "channelNumber": number}

    def copy_host(n):
        head = source_head
        require(d_source["hardwarePath"].startswith(head), "The drive object path %s is not below the head module" % d_source["hardwarePath"])
        return run.base + "DtDrive_%d/items/DtDriveItem_%d" % (n, n) + d_source["hardwarePath"][len(head):]

    def refuse(label, payload, code, text=None):
        def check():
            error = h.call_error("change_prepare", {"kind": KIND, "payload": payload, "plcPath": run.plc})
            require(error.get("code") == code, "Expected %s, observed %s: %s" % (code, error.get("code"), error.get("message")))
            require(text is None or text in (error.get("message") or ""), "The refusal does not name %r: %s" % (text, error.get("message")))
            return {"code": error["code"], "message": error.get("message"), "details": error.get("details")}
        h.report["refusals"][label] = h.stage("refuse " + label, check)

    targets = [{**copy(1), "technologyConnections": [sensor("DtEnc2", 0)]}, {**copy(2), "technologyConnections": [sensor("DtEnc2", 1)]}]
    refuse("no target for the TM encoder", {"sourceHardwarePath": drive, "copies": [copy(1), copy(2)]}, "NoAssociatedTechnologyObjects", "connectionTargetRequired")
    refuse("a target for one copy only", {"sourceHardwarePath": drive, "copies": [targets[0], copy(2)]}, "ConnectionTargetRequired", "DtDrive_2 sensor[0]")
    if mode == "shared":
        refuse("the shared object named without includeSharedTo", {"sourceHardwarePath": drive, "copies": targets, "technologyObjects": [shared]}, "SharedTechnologyObjectNotMapped", "includeSharedTo")
        refuse("includeSharedTo without a mapping", {"sourceHardwarePath": drive, "copies": targets, "includeSharedTo": True}, "SharedTechnologyObjectNotMapped", "sharedToTargetCopy")
    else:
        refuse("an object on another drive only", {"sourceHardwarePath": drive, "copies": targets, "technologyObjects": [shared]}, "TechnologyObjectNotAssociated", "exact address")
    refuse("the virtual axis", {"sourceHardwarePath": drive, "copies": targets, "technologyObjects": [virtual]}, "TechnologyObjectNotAssociated", "exact address")
    refuse("an explicit row for the drive slot", {"sourceHardwarePath": drive, "copies": [
        {**copy(1), "technologyConnections": [sensor("DtEnc2", 0), {"technologyPath": pos, "role": "actor", **main(d_source)}]}, targets[1]]}, "InvalidRequest", "automatically")
    require(h.stage("state after the refusals", snapshot) == base, "A refused preparation changed the project")

    def change(label, payload):
        def go():
            error, prepared = outcome(h, "change_prepare", {"kind": KIND, "payload": payload, "plcPath": run.plc})
            require(error is None, "%s was refused at prepare: %s" % (label, error))
            preview = prepared["preview"]
            plan = preview["driveTechnologyCopy"]
            record = {"changeId": prepared["changeId"], "plan": {k: plan.get(k) for k in ("source", "relationGraph", "selected", "skipped", "copies", "steps", "relationRule")},
                      "warnings": preview.get("warnings"), "effects": preview.get("effects"), "fingerprintScope": preview.get("fingerprintScope")}
            error, applied = outcome(h, "change_apply", {**h.apply_args(prepared), "compile": True, "save": True})
            status = h.tool("change_status", {"changeId": prepared["changeId"]})
            record["readbacks"] = [r for r in status.get("readbacks") or [] if str(r.get("role", "")).startswith(("drive-technology", "device-copy", "technology-"))]
            record["state"] = status["state"]
            if error:
                record["error"] = {k: error.get(k) for k in ("code", "message", "details")}
                if h.unresolved_admissions():
                    h.reconcile_admission("release the failed " + label)
                restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
                record.update(outcome="failedAtApply", restored=restored["state"], stateAfterRestore=h.tool("change_status", {"changeId": prepared["changeId"]})["state"])
                return record
            record.update(outcome="applied", stages=applied["stages"], compile=applied.get("compile"))
            return record
        result = h.stage(label, go)
        h.report["runs"][label] = result
        return result

    # N=2: the drive twice with DtPosAxis; the shared object skipped and reported.
    first = change("copy the drive twice with its technology objects", {"sourceHardwarePath": drive, "copies": targets})
    require(first["outcome"] == "applied", "The N=2 copy was not applied: %s" % first.get("error"))
    plan = first["plan"]
    require(plan["selected"] == [pos], "Selected: %s" % plan["selected"])
    skipped = {s["technologyPath"]: s["reason"] for s in plan["skipped"]}
    require(mode != "shared" or skipped.get(shared) == "sharedWithOtherDrive", "The shared object is not skipped and reported: %s" % plan["skipped"])
    require([s["kind"] for s in plan["steps"]] == ["hardware_copy_device", "to_copy", "to_connect"], "Steps: %s" % [s["kind"] for s in plan["steps"]])
    readback = next(r for r in first["readbacks"] if r["role"] == "drive-technology-copy-readback")
    require(readback["mismatches"] == [] and all(copy_row["verified"] for copy_row in readback["copies"]) and readback["source"]["unchanged"], "The readback has mismatches: %s" % readback["mismatches"])
    progress = next(r for r in first["readbacks"] if r["role"] == "drive-technology-copy-progress")
    require(progress.get("outcome") == "verified" and all(s["state"] == "verified" for s in progress["steps"]), "Progress: %s" % progress)
    drives = [run.base + "DtDrive_%d" % n for n in (1, 2)]
    require_clean_compile(first["compile"], not_compiled=[p for p in (row["targetPath"] for row in first["compile"].get("notCompiled") or []) if p in (drive, other, *drives)])
    copies = {n: run.to("DtPosAxis_DtDrive_%d" % n) for n in (1, 2)}
    cat = c.catalog("after the N=2 copy", axes + list(copies.values()))

    def independent():
        handles = {n: drive_handle(drives[n - 1], run.base + "DtDrive_%d/items/DtDriveItem_%d" % (n, n)) for n in (1, 2)}
        result = {"handles": handles, "copies": {}}
        source_parameters = c.parameters(pos, SENSORS)
        for n, path in copies.items():
            require(handles[n]["hardwarePath"] == copy_host(n), "Copy %d's drive object is at %s, not %s" % (n, handles[n]["hardwarePath"], copy_host(n)))
            key = "%s|MainTelegram" % handles[n]["hardwarePath"]
            require(cat["driveIndex"].get(key) == ["DtPosAxis_DtDrive_%d|actor" % n], "The reverse index of %s is %s" % (key, cat["driveIndex"].get(key)))
            slots = c.rows(path)
            require(slots["sensor[0]"][0] is True and all(v[0] is not True for k, v in slots.items() if k not in ("actor", "sensor[0]")), "Copy %d's slots: %s" % (n, slots))
            parameters = c.parameters(path, SENSORS)
            require(parameters == source_parameters, "Copy %d's encoder parameters %s differ from the source's %s" % (n, parameters, source_parameters))
            result["copies"][path] = {"slots": slots, "parameters": parameters, "driveIndexKey": key}
        source_key = "%s|MainTelegram" % d_source["hardwarePath"]
        expected_source = sorted(["DtPosAxis|actor"] + (["DtShared|sensor[0]"] if mode == "shared" else []))
        require(sorted(cat["driveIndex"].get(source_key) or []) == expected_source, "The source telegram's reverse index changed: %s" % cat["driveIndex"].get(source_key))
        after = snapshot()
        require(after["parameters"] == base["parameters"], "The source objects' encoder parameters changed")
        source_slots = [row for row in after["slots"] if row[0] in (pos, shared, virtual)]
        require(source_slots == [row for row in base["slots"] if row[0] in (pos, shared, virtual)], "A source slot changed")
        result["sourceTelegramIndex"] = cat["driveIndex"].get(source_key)
        result["stateAfter"] = after
        return result
    h.report["runs"]["copy the drive twice with its technology objects"]["independent"] = h.stage("independent readback of the N=2 copy", independent)
    after_first = h.report["runs"]["copy the drive twice with its technology objects"]["independent"]["stateAfter"]

    # Injected failure: copy 2 of a second change names a torque row on its drive's main telegram.
    torque = {"technologyPath": pos, "role": "torque", "hardwarePath": copy_host(4), **{k: v for k, v in d_source.items() if k != "hardwarePath"},
              "telegramType": "MainTelegram", "connectOption": "AllowAllModules"}
    failing = change("an injected failure in the second copy", {"sourceHardwarePath": drive, "copies": [
        {**copy(3), "technologyConnections": [sensor("DtEnc2", 0)]}, {**copy(4), "technologyConnections": [sensor("DtEnc2", 1), torque]}]})
    if failing["outcome"] == "failedAtApply":
        require(failing["restored"] == "restored", "The failed change was not restored: %s" % failing)
        error = failing["error"]
        require(error["code"] in ("DriveTechnologyCopyIncomplete", "MutationVerificationFailed"), "Unexpected failure code: %s" % error)
        # The failed change's details are the change view (details.progress is the project-edit progress); the per-copy report is
        # the drive-technology-copy-progress readback, which change_status and details.readbacks both carry.
        progress = next((r for r in failing["readbacks"] if r["role"] == "drive-technology-copy-progress"), None)
        require(progress and progress.get("outcome") == "failed" and len(progress["copies"]) == 2 and progress.get("failure"), "No per-copy progress: %s" % progress)
        require(any(r.get("role") == "drive-technology-copy-progress" for r in (error.get("details") or {}).get("readbacks") or []), "The error does not carry the per-copy progress")
        require(all(copy_row["name"] in error["message"] for copy_row in progress["copies"]), "The error message does not name every copy: %s" % error["message"])
        failing["failure"] = progress["failure"]
        failing["perCopy"] = [{"name": row["name"], "device": row["device"], "technologyObjects": row["technologyObjects"]} for row in progress["copies"]]
        restored_state = h.stage("state after restore", snapshot)
        require(restored_state == after_first, "The restored project differs from the state before the failed change")
    else:
        h.report["boundaries"]["injected failure not observed"] = failing

    # The shared object with an explicit mapping: copied for DtDrive_5 only, without DtOther's actor connection.
    if mode == "shared":
        mapped = change("the shared object with an explicit mapping", {"sourceHardwarePath": drive, "includeSharedTo": True, "sharedToTargetCopy": {shared: ["DtDrive_5"]},
                                                                      "copies": [{**copy(5), "technologyConnections": [sensor("DtEnc1", 1)]}]})
        plan = mapped["plan"]
        require(sorted(plan["selected"]) == sorted([pos, shared]), "Mapped selection: %s" % plan["selected"])
        target = next(t for copy_row in plan["copies"] for t in copy_row["technologyObjects"] if t["sourceTechnologyPath"] == shared)
        require(target["expectedSlots"]["actor"]["source"] == "strippedOtherDrive" and target["expectedSlots"]["sensor[0]"]["expect"] == "telegram",
                "The shared copy's plan: %s" % target["expectedSlots"])
        if mapped["outcome"] == "failedAtApply":
            require(mapped["restored"] == "restored", "The mapped shared copy was not restored: %s" % mapped)
            require(h.stage("state after the mapped attempt", snapshot) == after_first, "The restored project differs after the mapped attempt")
            h.report["boundaries"]["shared object with an explicit mapping"] = {k: mapped.get(k) for k in ("error", "readbacks", "restored")}
    c.catalog("final", axes + list(copies.values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "dtc_", "#371 drive_copy_with_technology_objects on a CPU 1511T-1 PN with SINAMICS G120C PN drives", LIMITATIONS, []).run(body)
