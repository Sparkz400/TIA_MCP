"""Qualify hardware_copy_device (#354) natively: bulk copies of a SINAMICS drive device in owned scratch CPU 1511-1 PN projects.

Run A (the standard Debug worker): the scratch CPU's PROFINET interface and one SINAMICS G120C PN (the newest catalog entry
with a firmware suffix) join one subnet, and the drive joins the CPU's new IO system. Typed refusals (copy count, missing,
repeated, used and unusable addresses, unknown subnet, IO system and group, a name collision, replacing the source) change
nothing. Three copies with distinct names, head module names and addresses join the subnet and the IO system in one change
with checkpoint, compile and save; the readback, the configured-hardware preservation, hardware_inspect, drive_observe
(parameters equal to the source's) and the project library's master copies (none left) are checked, and the source is
unchanged. A copy named like an existing copy is refused, then accepted with replaceExisting, whose preview lists the
deleted device. That change is restored from its checkpoint. Optionally one copy of another family (G220 or S210) records
what V21 does for it.

Run B (a DeviceCopyQualification=true build of the worker, --qualification-worker): with TIAMCP_DEVICE_COPY_FIXTURE_GROUP
the first copy creates and targets a device user group, whose membership is read back; with TIAMCP_DEVICE_COPY_FAIL_AFTER=2 a
three-copy change fails after its second copy: the error names the created devices, the master copy is gone, and
change_restore returns the project to its exact state before the change.
"""
from __future__ import annotations

import argparse
import os
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change

DEVICE = "TiaMcpDrive"
SUBNET = "DriveNet"
IO_SYSTEM = "DriveIoSystem"
GROUP = "CopyGroup"
PARAMETERS = [1120, 1121, 1082, 922]
LIMITATIONS = [
    "SINAMICS G120C PN copies in owned scratch CPU 1511-1 PN V4.1 projects; other families are recorded per family, not claimed.",
    "Startdrive drives expose no device compile service: every compile lists the drives under notCompiled, so 'compiles' means "
    "the PLC station compiles with the copies in its IO system.",
    "The device user group and the injected failure exist only in a DeviceCopyQualification=true worker build (run B); the shipped "
    "worker has neither. The group is created with DeviceUserGroupComposition.Create, because no MCP route creates device groups.",
    "Offline engineering only; no download, commissioning or online access.",
]


def outcome(h, name, arguments):
    result = h.client.request("tools/call", {"name": name, "arguments": arguments})
    content = result.get("structuredContent") or {}
    return ((content.get("error") or {"text": result.get("content")}) if result.get("isError") else None), content


def interface(h, device):
    """The device's IO-device interface (a network node and an IO connector; a G220 also has a service interface)."""
    rows = sorted((r for r in h.tool("hardware_inspect", {"hardwarePath": device, "maxItems": 2000})["items"]
                   if r["path"].startswith(device + "/") and r.get("network", {}).get("nodes")), key=lambda r: (not r["network"].get("ioConnectors"), r["path"]))
    require(rows, "No network interface under " + device)
    return rows[0]


def node_view(row):
    node = row["network"]["nodes"][0]
    attributes = {a["name"]: a.get("value") for a in node.get("attributes") or []}
    return {"path": row["path"], "address": attributes.get("Address"), "subnet": (node.get("subnet") or {}).get("name"),
            "ioSystems": [(c.get("connectedToIoSystem") or {}).get("name") for c in row["network"].get("ioConnectors", [])]}


def interface_view(h, device):
    return node_view(interface(h, device))


def hardware(h):
    """Every device and item row of a fresh device_inventory capture (path, kind, type, IP): the basis for unchanged states."""
    page = h.tool("device_inventory", {"count": 200})
    rows = list(page["rows"])
    while page.get("nextOffset"):
        page = h.tool("device_inventory", {"snapshotId": page["snapshot"]["snapshotId"], "offset": page["nextOffset"], "count": 200})
        rows.extend(page["rows"])
    require(len(rows) == page["snapshot"]["totalRows"], "device_inventory paging lost rows")
    return {r["path"]: {"kind": r["kind"], "name": r["name"], "typeIdentifier": r["configured"]["typeIdentifier"].get("value"),
                        "ip": r["configured"]["ip"].get("value")} for r in rows}


def devices(h, root):
    return sorted(p for p, r in hardware(h).items() if r["kind"] == "device" and p.startswith(root + "/"))


def master_copies(h):
    return sorted(x.get("masterCopyPath") or x.get("name") for x in h.query(h.project_library())["items"] if x.get("kind") == "masterCopy")


def parameters(h, device, head):
    """Listed parameters of the drive objects under one device. drive_observe takes a drive item path: the head module's,
    else (when that item holds no drive objects) every drive of the project, filtered by the device path."""
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "hardwarePath": device + "/items/" + head, "parameterNumbers": PARAMETERS})
    if error and error.get("code") in ("HardwareNotFound", "InvalidRequest", "UnsupportedCapability"):
        error, result = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": PARAMETERS})
    require(error is None, "drive_observe failed: %s" % error)
    rows = {}
    for drive in result["drives"]:
        if not drive["hardwarePath"].startswith(device + "/"):
            continue
        for obj in drive["driveObjects"]:
            for p in obj["snapshot"]["parameters"]:
                rows["%s:%s" % (obj.get("driveObjectNumber", obj.get("driveObjectIndex")), p["name"])] = p.get("value")
    return rows


def g120c(h):
    entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
    rows = sorted((e for e in entries if "G120C PN" in (e.get("typeName") or "") and e.get("typeIdentifier", "").startswith("OrderNumber:") and "/" in e["typeIdentifier"]),
                  key=lambda e: [int(x) for x in e["typeIdentifier"].rsplit("/", 1)[1].split(".") if x.isdigit()])
    require(rows, "No SINAMICS G120C PN with a firmware suffix in the installed catalog")
    return rows[-1]["typeIdentifier"]


def setup(h):
    """Owned scratch, subnet, one G120C PN as IO device of the CPU; returns (root, plc, source device path)."""
    plc = h.owned_scratch("device copy")
    h.watch_owned_tia()
    root = "/projects/%s" % h.tool("tia_session_status")["projects"][0]["name"]
    devices_root = root + "/devices/"
    drive_type = h.report["driveType"] = g120c(h)
    controller = interface(h, devices_root + "ScratchStation")
    change(h, "network_configure", {"hardwarePath": controller["path"], "nodeName": controller["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                    "attributes": {"Address": "192.0.2.10", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    controller = interface(h, devices_root + "ScratchStation")
    change(h, "hardware_add", {"typeIdentifier": drive_type, "deviceName": DEVICE, "itemName": DEVICE + "Item"}, {}, compile=False)
    port = interface(h, devices_root + DEVICE)
    change(h, "network_configure", {"hardwarePath": port["path"], "nodeName": port["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                    "attributes": {"Address": "192.0.2.20", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    port = interface(h, devices_root + DEVICE)
    change(h, "network_io_assign", {"hardwarePath": port["path"], "connectorIndex": 0, "controllerHardwarePath": controller["path"], "controllerIndex": 0,
                                    "createIoSystemName": IO_SYSTEM}, {"plcPath": plc})
    return root, plc, devices_root + DEVICE


def copy_row(n, ip, io=True, prefix="Copy"):
    row = {"name": "%s_%d" % (prefix, n), "headModuleName": "%sAxis_%d" % (prefix, n), "ipAddress": ip, "subnetName": SUBNET}
    if io:
        row["ioSystemName"] = IO_SYSTEM
    return row


def refuse(h, label, payload, code):
    """A refused preparation changes no hardware and leaves no master copy."""
    def check():
        before, masters = hardware(h), master_copies(h)
        error, _ = outcome(h, "change_prepare", {"kind": "hardware_copy_device", "payload": payload})
        require(error and error.get("code") == code, "Expected %s, observed %s" % (code, error))
        require(hardware(h) == before and master_copies(h) == masters, "A refused preparation changed the project")
        return {"code": error["code"], "message": error.get("message")}
    return h.stage("refuse: " + label, check)


def readback(applied):
    rows = [r for r in applied["readbacks"] if r["role"] == "device-copy-readback"]
    require(len(rows) == 1, "Expected one device-copy-readback")
    return rows[0]["copy"]


def verify_copies(h, root, source, rows, source_before, parameters_before, group=None):
    """device_inventory, hardware_inspect and drive_observe agree with the request; the source is unchanged."""
    def check():
        inventory = hardware(h)
        container = (group + "/devices/") if group else root + "/devices/"
        result = {}
        for row in rows:
            path = container + row["name"]
            require(inventory.get(path, {}).get("kind") == "device", "%s is not a device row" % path)
            require(path + "/items/" + row["headModuleName"] in inventory, "%s lacks head module %s" % (path, row["headModuleName"]))
            node = interface_view(h, path)
            require(node["address"] == row["ipAddress"] and node["subnet"] == row["subnetName"], "%s network differs: %s" % (path, node))
            # The first IO connector joins the IO system; the others (a G120C PN has a shared-device one) stay unassigned.
            require(node["ioSystems"][:1] == [row.get("ioSystemName")] and not any(node["ioSystems"][1:]), "%s IO system differs: %s" % (path, node))
            observed = parameters(h, path, row["headModuleName"])
            require(observed == parameters_before, "%s parameters differ from the source: %s vs %s" % (path, observed, parameters_before))
            result[path] = {"node": node, "parameters": observed}
        require(interface_view(h, source) == source_before, "The source device changed: %s" % interface_view(h, source))
        return result
    return h.stage("device_inventory, hardware_inspect and drive_observe read the copies back", check)


def body_standard(h):
    root, plc, source = setup(h)
    h.report["source"] = source
    source_before = h.report["sourceBefore"] = interface_view(h, source)
    parameters_before = h.report["sourceParameters"] = h.stage("drive_observe the source parameters", lambda: parameters(h, source, DEVICE + "Item"))
    require(parameters_before, "drive_observe read no parameter of the source")
    masters_before = h.report["masterCopiesBefore"] = master_copies(h)

    three = [copy_row(1, "192.0.2.31"), copy_row(2, "192.0.2.32"), copy_row(3, "192.0.2.33")]
    base = {"sourceHardwarePath": source}
    refusals = h.report["refusals"] = {}
    refusals["noCopy"] = refuse(h, "no copy", {**base, "copies": []}, "DeviceCopyCountOutOfRange")
    refusals["tooMany"] = refuse(h, "257 copies", {**base, "copies": [copy_row(n, "10.%d.%d.1" % (n // 250, n % 250 + 1)) for n in range(1, 258)]}, "DeviceCopyCountOutOfRange")
    refusals["missingAddress"] = refuse(h, "a copy without ipAddress", {**base, "copies": [{k: v for k, v in three[0].items() if k != "ipAddress"}]}, "InvalidIpAddress")
    refusals["broadcastAddress"] = refuse(h, "the subnet's broadcast address", {**base, "copies": [copy_row(1, "192.0.2.255")]}, "InvalidIpAddress")
    refusals["repeatedAddress"] = refuse(h, "two copies with one address", {**base, "copies": [three[0], copy_row(2, "192.0.2.31")]}, "AddressConflict")
    refusals["usedAddress"] = refuse(h, "the CPU's address", {**base, "copies": [copy_row(1, "192.0.2.10")]}, "AddressInUse")
    refusals["repeatedName"] = refuse(h, "two copies with one name", {**base, "copies": [three[0], {**three[1], "name": "copy_1"}]}, "DuplicateCopyName")
    refusals["unknownSubnet"] = refuse(h, "an unknown subnet", {**base, "copies": [{**three[0], "subnetName": "NoSuchNet"}]}, "SubnetNotFound")
    refusals["unknownIoSystem"] = refuse(h, "an unknown IO system", {**base, "copies": [{**three[0], "ioSystemName": "NoSuchIoSystem"}]}, "IoSystemNotFound")
    refusals["unknownGroup"] = refuse(h, "an unknown device user group", {**base, "copies": three, "targetGroupPath": root + "/groups/NoSuchGroup"}, "GroupNotFound")
    refusals["sourceName"] = refuse(h, "a copy named like the source", {**base, "copies": [{**three[0], "name": DEVICE}]}, "ObjectExists")
    refusals["replaceSource"] = refuse(h, "replacing the source", {**base, "copies": [{**three[0], "name": DEVICE}], "replaceExisting": True}, "InvalidRequest")
    refusals["deviceItemSource"] = refuse(h, "a device item as source", {"sourceHardwarePath": interface(h, source)["path"], "copies": three}, "InvalidRequest")

    # Scenario 1: three copies, subnet and IO system.
    prepared = h.prepare("hardware_copy_device", {**base, "copies": three})
    preview = prepared["preview"]["deviceCopy"] if "preview" in prepared else prepared["deviceCopy"]
    require([c["devicePath"] for c in preview["copies"]] == [root + "/devices/" + r["name"] for r in three] and preview["deletions"] == [], "Preview differs: %s" % preview)
    applied = h.apply_prepared("hardware_copy_device", prepared)
    result = readback(applied)
    require(result["source"]["unchanged"] and result["masterCopy"]["deleted"] and len(result["copies"]) == 3, "Readback: %s" % result)
    require("configured_hardware_preservation_verified" in applied["stages"], "Stages: %s" % applied["stages"])
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    require(status["state"] == "applied", "change_status: %s" % status["state"])
    h.report["threeCopies"] = {"changeId": prepared["changeId"], "preview": preview, "readback": result, "stages": applied["stages"],
                               "compile": {"targets": [t.get("targetPath") for t in (applied.get("compile") or {}).get("targets", [])],
                                           "notCompiled": [x.get("target") for x in (applied.get("compile") or {}).get("notCompiled") or []],
                                           "errorCount": (applied.get("compile") or {}).get("errorCount")}}
    h.report["threeCopiesInspect"] = verify_copies(h, root, source, three, source_before, parameters_before)
    require(master_copies(h) == masters_before, "A master copy was left in the project library")

    # Scenario 2: a name collision refuses, then replaceExisting deletes the earlier copy and creates the new one.
    replacement = [{**copy_row(1, "192.0.2.41"), "headModuleName": "ReplacedAxis_1"}]
    refusals["collision"] = refuse(h, "a copy named like an earlier copy", {**base, "copies": replacement}, "ObjectExists")
    before_replace = hardware(h)
    prepared = h.prepare("hardware_copy_device", {**base, "copies": replacement, "replaceExisting": True})
    preview = prepared["preview"]["deviceCopy"] if "preview" in prepared else prepared["deviceCopy"]
    require([d["devicePath"] for d in preview["deletions"]] == [root + "/devices/Copy_1"], "Preview deletions: %s" % preview["deletions"])
    applied = h.apply_prepared("hardware_copy_device", prepared)
    result = readback(applied)
    require(result["deletedDevices"] == [root + "/devices/Copy_1"], "Deleted: %s" % result["deletedDevices"])
    h.report["replace"] = {"changeId": prepared["changeId"], "deletions": preview["deletions"], "readback": result, "stages": applied["stages"]}
    h.report["replaceInspect"] = verify_copies(h, root, source, replacement, source_before, parameters_before)
    restored = h.stage("restore the replacement from its checkpoint", lambda: h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]}))
    h.report["replaceRestored"] = {"state": restored["state"], "stages": restored["stages"]}
    require(hardware(h) == before_replace, "The restored project differs from the state before the replacement")
    require("configured_hardware_recovery_verified" in restored["stages"], "Restore stages: %s" % restored["stages"])

    other_family(h, root)


def other_family(h, root):
    """One copy of a G220 or S210 records what V21 does for that family; a refusal is recorded, not raised."""
    families = h.report["otherFamilies"] = {}
    for family, search in (("G220", "G220"), ("S210", "S210")):
        entries = [e for e in h.tool("hardware_catalog_search", {"filter": search, "maxItems": 200})["entries"]
                   if e.get("typeIdentifier", "").startswith("OrderNumber:") and "/" in e["typeIdentifier"]]
        if not entries:
            families[family] = {"catalog": "no entry with a firmware suffix"}
            continue
        identifier = sorted(entries, key=lambda e: e["typeIdentifier"])[-1]["typeIdentifier"]
        row = families[family] = {"typeIdentifier": identifier}
        name = "Src" + family
        error, prepared = outcome(h, "change_prepare", {"kind": "hardware_add", "payload": {"typeIdentifier": identifier, "deviceName": name, "itemName": name + "Item"}})
        if error:
            row["hardwareAdd"] = error
            continue
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "compile": False, "save": False}})
        if result.get("isError"):
            row["hardwareAdd"] = (result.get("structuredContent") or {}).get("error")
            continue
        try:
            port = interface(h, root + "/devices/" + name)
        except AssertionError as missing:
            row["interface"] = str(missing)
            continue
        error, _ = outcome(h, "change_prepare", {"kind": "network_configure", "payload": {"hardwarePath": port["path"], "nodeName": port["network"]["nodes"][0]["name"],
                                                                                            "subnetName": SUBNET, "attributes": {"Address": "192.0.2.%d" % (60 if family == "G220" else 70)}}})
        if error:
            row["networkConfigure"] = error
        else:
            result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(_), "compile": False, "save": False}})
            if result.get("isError"):
                row["networkConfigure"] = (result.get("structuredContent") or {}).get("error")
        payload = {"sourceHardwarePath": root + "/devices/" + name, "copies": [{"name": name + "_Copy", "headModuleName": name + "CopyAxis",
                                                                                 "ipAddress": "192.0.2.%d" % (61 if family == "G220" else 71), "subnetName": SUBNET,
                                                                                 "ioSystemName": IO_SYSTEM}]}
        error, prepared = outcome(h, "change_prepare", {"kind": "hardware_copy_device", "payload": payload})
        if error:
            row["prepare"] = error
            continue
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": h.apply_args(prepared)})
        content = result.get("structuredContent") or {}
        if result.get("isError"):
            row["apply"] = {k: (content.get("error") or {}).get(k) for k in ("code", "message")}
            restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
            row["restored"] = restored["state"]
        else:
            row["apply"] = {"state": content.get("state"), "readback": readback(h.tool("change_status", {"changeId": prepared["changeId"]}))}
        h.persist()


def body_qualification(h):
    root, plc, source = setup(h)
    h.report["source"] = source
    source_before = interface_view(h, source)
    parameters_before = h.stage("drive_observe the source parameters", lambda: parameters(h, source, DEVICE + "Item"))
    group = root + "/groups/" + GROUP

    # Scenario 4: one copy into a device user group (the fixture group is created by this qualification build).
    rows = [copy_row(1, "192.0.2.51", prefix="Grouped")]
    prepared = h.prepare("hardware_copy_device", {"sourceHardwarePath": source, "copies": rows, "targetGroupPath": group})
    preview = prepared["preview"] if "preview" in prepared else prepared
    require((preview.get("qualificationFixture") or {}).get("createdDeviceUserGroup") == GROUP, "The fixture group was not created: %s" % preview.get("qualificationFixture"))
    applied = h.apply_prepared("hardware_copy_device", prepared)
    result = readback(applied)
    require(result["copies"][0]["devicePath"] == group + "/devices/Grouped_1", "Group copy path: %s" % result["copies"][0]["devicePath"])
    h.report["group"] = {"changeId": prepared["changeId"], "fixture": preview["qualificationFixture"], "readback": result, "stages": applied["stages"]}
    h.report["groupInspect"] = verify_copies(h, root, source, rows, source_before, parameters_before, group=group)
    members = h.stage("device user group membership", lambda: [d for d in devices(h, root) if d.startswith(group + "/devices/")])
    require(members == [group + "/devices/Grouped_1"], "Group members: %s" % members)

    # Scenario 3: a failure injected after the second of three copies.
    before, masters = hardware(h), master_copies(h)
    rows = [copy_row(n, "192.0.2.%d" % (80 + n), prefix="Fault") for n in (1, 2, 3)]
    prepared = h.prepare("hardware_copy_device", {"sourceHardwarePath": source, "copies": rows})
    dispatch = {"kind": "hardware_copy_device", "changeId": prepared["changeId"], "state": "dispatching", "expectedFailure": True}
    h.report["mutations"].append(dispatch)

    def failing():
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        require(result.get("isError") is True, "The injected failure did not fail the change")
        error = (result.get("structuredContent") or {}).get("error") or {}
        require(error.get("code") == "DeviceCopyIncomplete", "Error: %s" % error)
        return error
    error = h.stage("apply with a failure injected after the second copy", failing)
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    require(status["state"] == "recovery_required", "State after the injected failure: %s" % status["state"])
    details = next((r["details"] for r in status.get("readbacks", []) if r.get("role") == "failure-details"), None) or (error.get("details") or {})
    require(details and details["masterCopy"]["deleted"] and not details["masterCopy"]["nameStillListed"], "Master copy after failure: %s" % details.get("masterCopy"))
    require([r["index"] for r in details["createdDevices"] if r.get("completed")] == [0, 1] and details.get("failedCopy") is None and details["cause"]["code"] == "QualificationFaultInjected", "Details: %s" % details)
    partial = devices(h, root)
    require(root + "/devices/Fault_1" in partial and root + "/devices/Fault_2" in partial and root + "/devices/Fault_3" not in partial, "Partial devices: %s" % partial)
    require(master_copies(h) == masters, "A master copy was left after the failure")
    restored = h.stage("restore the failed copy from its checkpoint", lambda: h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]}))
    dispatch["state"] = "restored"
    require(hardware(h) == before and master_copies(h) == masters, "The restored project differs from the state before the failed copy")
    require("configured_hardware_recovery_verified" in restored["stages"], "Restore stages: %s" % restored["stages"])
    h.report["injectedFailure"] = {"changeId": prepared["changeId"], "error": {k: error.get(k) for k in ("code", "message")}, "details": details,
                                   "partialDevices": partial, "restored": {"state": restored["state"], "stages": restored["stages"]}}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--qualification-worker", type=Path, help="A worker built with -p:DeviceCopyQualification=true, for run B")
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--skip-standard", action="store_true", help="Run only run B")
    args = parser.parse_args()
    args.runner = __file__
    if not args.skip_standard:
        Harness(args, "dc_", "#354 hardware_copy_device with SINAMICS G120C PN copies in one owned scratch CPU 1511-1 PN", LIMITATIONS, []).run(body_standard)
    if args.qualification_worker:
        os.environ["TIAMCP_DEVICE_COPY_FIXTURE_GROUP"] = GROUP
        os.environ["TIAMCP_DEVICE_COPY_FAIL_AFTER"] = "2"
        args.worker = args.qualification_worker
        Harness(args, "dq_", "#354 hardware_copy_device group copy and injected failure (DeviceCopyQualification build)", LIMITATIONS, []).run(body_qualification)
