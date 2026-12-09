"""Qualify drive_replace_from_reference (#372) natively: drives replaced from a reference drive in owned scratch CPU 1511-1 PN projects.

Fixture (both runs): the scratch CPU's PROFINET interface and three SINAMICS G120C PN (the newest catalog entry with a firmware
suffix) join one subnet and the CPU's new IO system; port cabling CPU Port_1 - T1 Port_1, T1 Port_2 - T2 Port_1, T2 Port_2 - Ref
Port_1; PLC tags on T1's and T2's telegram addresses. The reference then gets main telegram 20 and another p1082
(drive_telegram_set, drive_parameter_set), so it differs from the targets in configuration, telegram and parameter.

Run A (the standard Debug worker): typed refusals before any deletion (no acknowledgeReplace, the reference among the targets,
a target of another G120C article, the reference's telegram set on targets whose grown ranges overlap other I/O); then T1 and
T2 are replaced in one change (telegrams: target, compareParameters) with checkpoint, compile and save. Independent reads check
each target's identity (names, IP address, PROFINET device name, device number, IO system, port partners), telegram rows with
start addresses, p1082 equal to the reference's, the reference and the PLC tags unchanged and no master copy left. The change is
then restored from its checkpoint.

Run C (the standard Debug worker) proves the identity writes: a padding drive DrvPad joins the IO system before T1 and T2 and
leaves it again (network_io_assign disconnect; hardware_delete deletes pluggable items, not devices), so the lowest free device
number and telegram addresses are no longer the targets' own; T1 and T2 get 192.0.2.57 and .45 (no neighbors of other
addresses: a first attempt with .58 showed that TIA gives a recreated drive the highest address + 1) and PROFINET device
names set directly (generation off). The replacement must write each target's IP address, PROFINET device name and its
generation mode, device number and telegram start addresses (restore rows "written") and read them back equal, so TIA's own
assignment on paste cannot coincidentally match. Then the change is restored.

Run B (a DriveReplaceQualification=true build of the worker, --qualification-worker): with
TIAMCP_DRIVE_REPLACE_FAIL_AFTER_DELETE=2 the change fails right after deleting T2: DriveReplaceIncomplete with per-target
outcomes, recovery_required, no master copy left, and change_restore returns the project to its state before the change.
"""
from __future__ import annotations

import argparse
import os
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change
from qualify_device_copy import g120c, hardware, interface, master_copies, outcome

SUBNET = "DriveNet"
IO_SYSTEM = "DriveIoSystem"
KIND = "drive_replace_from_reference"
REF, T1, T2, OTHER, PAD = "DrvRef", "DrvT1", "DrvT2", "DrvOther", "DrvPad"
# Run C: the targets' own identity values, none of which TIA hands out next once DrvPad has left the IO system.
IDENTITY = {T1: ("192.0.2.57", "axis-left"), T2: ("192.0.2.45", "axis-right")}
IDENTITY_WRITES = ("node.Address", "node.PnDeviceNameAutoGeneration", "node.PnDeviceName", "connector.PnDeviceNumber", "telegrams[0/0].startAddresses")
TABLE = "DriveTags"
LIMITATIONS = [
    "SINAMICS G120C PN drives in owned scratch CPU 1511-1 PN V4.1 projects; G220, S210 and other families are not claimed.",
    "Startdrive drives expose no device compile service: every compile lists the drives under notCompiled, so 'compiles' means "
    "the PLC station compiles with the replaced drives in its IO system.",
    "The injected failure exists only in a DriveReplaceQualification=true worker build (run B); the shipped worker has none.",
    "No safety drive: the PROFIsafe destination restore (Failsafe_FDestinationAddress) is not natively qualified.",
    "Offline engineering only; no download, commissioning or online access.",
]


def network_view(h, device):
    """The identity the replacement must keep, read by hardware_inspect: node attributes and subnet, IO connectors, port partners."""
    row = interface(h, device)
    network = row["network"]
    node = network["nodes"][0]
    return {"path": row["path"], "subnet": (node.get("subnet") or {}).get("name"),
            "node": {a["name"]: a.get("value") for a in node.get("attributes") or []},
            "connectors": [{"ioSystem": {k: (c.get("connectedToIoSystem") or {}).get(k) for k in ("state", "name", "number")},
                            "attributes": {a["name"]: a.get("value") for a in c.get("attributes") or []}} for c in network.get("ioConnectors", [])],
            "ports": [{"port": (p.get("port") or {}).get("ownerHardwarePath"), "partners": sorted(x.get("ownerHardwarePath") for x in p.get("connectedPorts") or [])}
                      for p in network.get("ports", [])]}


def port(h, device, number):
    return network_view(h, device)["ports"][number - 1]["port"]


def drive(h, device, numbers=(1082, 1120)):
    """drive_observe of the device's one drive item: its path, drive object handle, telegram rows and listed parameters."""
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": list(numbers)})
    require(error is None, "drive_observe failed: %s" % error)
    drives = [d for d in result["drives"] if d["hardwarePath"].startswith(device + "/")]
    require(len(drives) == 1 and len(drives[0]["driveObjects"]) == 1, "Expected one drive with one drive object under %s: %s" % (device, drives))
    obj = drives[0]["driveObjects"][0]
    key = "driveObjectIndex" if "driveObjectIndex" in obj else "driveObjectNumber"
    require(obj["snapshot"].get("telegramsComplete") is not False, "Telegrams of %s are incomplete" % device)
    return {"hardwarePath": drives[0]["hardwarePath"], "handle": {key: obj[key]}, "telegrams": obj["snapshot"]["telegrams"],
            "parameters": {p["name"]: p.get("value") for p in obj["snapshot"]["parameters"]}}


def tags(h, plc):
    """User tags and system constants of every tag table: the PLC side the replacement must leave unchanged (tags) or reports (constants)."""
    tables = h.tool("software_inspect", {"plcPath": plc, "maxItems": 2000})["tagTables"]
    return ({t["path"]: sorted((x["name"], x.get("dataType"), x.get("logicalAddress")) for x in t.get("tags") or []) for t in tables},
            {c["name"]: c.get("value") for t in tables for c in t.get("constants") or [] if c.get("kind") == "system"})


def main_input(telegrams):
    rows = [t for t in telegrams if t["type"] == "MainTelegram"]
    require(len(rows) == 1, "Expected one main telegram: %s" % telegrams)
    addresses = {a["id"]: a for a in rows[0]["addresses"]}
    return rows[0], addresses["Input"]["startAddress"], addresses["Output"]["startAddress"]


def add_drive(h, root, name, type_identifier, ip, plc, controller, create_io_system):
    change(h, "hardware_add", {"typeIdentifier": type_identifier, "deviceName": name, "itemName": name + "Item"}, {}, compile=False)
    if ip is None:
        return
    row = interface(h, root + "/devices/" + name)
    change(h, "network_configure", {"hardwarePath": row["path"], "nodeName": row["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                    "attributes": {"Address": ip, "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    row = interface(h, root + "/devices/" + name)
    assign = {"hardwarePath": row["path"], "connectorIndex": 0, "controllerHardwarePath": controller, "controllerIndex": 0}
    if create_io_system:
        assign["createIoSystemName"] = IO_SYSTEM
    change(h, "network_io_assign", assign, {"plcPath": plc})


def setup(h, label, other=False, identity=False):
    """Owned scratch, subnet, IO system, T1, T2 and Ref (in that order, so the reference's grown range stays free), port cabling,
    tags on T1's and T2's main telegram inputs and T1's output, then the reference's telegram 20 and p1082. Returns the fixture.
    identity (run C): DrvPad first, T1 and T2 at IDENTITY's addresses with directly set PROFINET device names, DrvPad off the IO system."""
    plc = h.owned_scratch(label)
    h.watch_owned_tia()
    root = "/projects/%s" % h.tool("tia_session_status")["projects"][0]["name"]
    devices = root + "/devices/"
    drive_type = h.report["driveType"] = g120c(h)
    controller = interface(h, devices + "ScratchStation")
    change(h, "network_configure", {"hardwarePath": controller["path"], "nodeName": controller["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                    "attributes": {"Address": "192.0.2.10", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    controller = interface(h, devices + "ScratchStation")["path"]
    order = ((T1, "192.0.2.21"), (T2, "192.0.2.22"), (REF, "192.0.2.20"))
    if identity:
        order = ((PAD, "192.0.2.21"), (T1, IDENTITY[T1][0]), (T2, IDENTITY[T2][0]), (REF, "192.0.2.20"))
    for n, (name, ip) in enumerate(order):
        add_drive(h, root, name, drive_type, ip, plc, controller, n == 0)
    if other:
        entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
        firmware = drive_type.rsplit("/", 1)[1]
        others = sorted(e["typeIdentifier"] for e in entries if "G120C PN" in (e.get("typeName") or "") and e.get("typeIdentifier", "").startswith("OrderNumber:")
                        and e["typeIdentifier"].endswith("/" + firmware) and e["typeIdentifier"] != drive_type)
        require(others, "No other G120C PN article with firmware %s in the installed catalog" % firmware)
        h.report["otherType"] = others[0]
        add_drive(h, root, OTHER, others[0], None, plc, controller, False)
    for (a, pa), (b, pb) in (((devices + "ScratchStation", 1), (devices + T1, 1)), ((devices + T1, 2), (devices + T2, 1)), ((devices + T2, 2), (devices + REF, 1))):
        change(h, "hardware_port_connect", {"hardwarePath": port(h, a, pa), "partnerHardwarePath": port(h, b, pb)}, {})
    pad = None
    if identity:
        # Two changes: network_configure checks writability at prepare, and PnDeviceName is writable only once generation is off.
        for name, (_, pn_name) in IDENTITY.items():
            for attributes in ({"PnDeviceNameAutoGeneration": False}, {"PnDeviceName": pn_name}):
                row = interface(h, devices + name)
                change(h, "network_configure", {"hardwarePath": row["path"], "nodeName": row["network"]["nodes"][0]["name"], "attributes": attributes}, {}, compile=False)
        pad = {"network": network_view(h, devices + PAD), "telegrams": drive(h, devices + PAD)["telegrams"]}
        change(h, "network_io_assign", {"hardwarePath": interface(h, devices + PAD)["path"], "connectorIndex": 0, "disconnect": True}, {"plcPath": plc})
    t1, t2 = drive(h, devices + T1), drive(h, devices + T2)
    _, t1_in, t1_out = main_input(t1["telegrams"])
    _, t2_in, _ = main_input(t2["telegrams"])
    change(h, "tag_table_create", {"tagTableName": TABLE}, {"plcPath": plc})
    items = [{"tagTableName": TABLE, "name": name, "dataTypeName": "Word", "logicalAddress": address}
             for name, address in (("T1Status", "%%IW%d" % t1_in), ("T1Control", "%%QW%d" % t1_out), ("T2Status", "%%IW%d" % t2_in))]
    change(h, "tag_create", {"items": items}, {"plcPath": plc})
    ref = drive(h, devices + REF)
    main, _, _ = main_input(ref["telegrams"])
    if main["number"] != 20:
        change(h, "drive_telegram_set", {"hardwarePath": ref["hardwarePath"], **ref["handle"], "operation": "change", "telegramType": "MainTelegram",
                                         "telegramNumber": 20, "expectedTelegrams": ref["telegrams"]}, {})
    ref = drive(h, devices + REF)
    # The first scalar floating-point row (as qualify_drives picks it): drive_parameter_set writes scalar values only.
    name, before = next(((n, v) for n, v in ref["parameters"].items() if (v or {}).get("kind") == "scalar" and "Single" in ((v or {}).get("type") or "")), (None, None))
    require(name, "No scalar floating-point p1082/p1120 row on the reference: %s" % ref["parameters"])
    h.report["parameterRows"] = ref["parameters"]
    value = 1234.5 if (before or {}).get("text") != "1234.5" else 1500.0
    change(h, "drive_parameter_set", {"hardwarePath": ref["hardwarePath"], **ref["handle"], "parameters": [{"name": name, "expected": before, "value": value}]}, {})
    return {"plc": plc, "root": root, "devices": devices, "parameter": name, "value": value, "pad": pad}


def state(h, fx, names):
    """Everything the replacement is checked against: identities, drives, tags, constants, inventory and master copies."""
    tag_rows, constants = tags(h, fx["plc"])
    return {"network": {n: network_view(h, fx["devices"] + n) for n in names}, "drives": {n: drive(h, fx["devices"] + n) for n in names},
            "tags": tag_rows, "constants": constants, "inventory": hardware(h), "masterCopies": master_copies(h)}


def refuse(h, label, payload, code):
    """A refused preparation deletes nothing, changes no hardware or tag and leaves no master copy."""
    def check():
        before, masters = hardware(h), master_copies(h)
        error, _ = outcome(h, "change_prepare", {"kind": KIND, "payload": payload})
        require(error and error.get("code") == code, "Expected %s, observed %s" % (code, error))
        require(hardware(h) == before and master_copies(h) == masters, "A refused preparation changed the project")
        return {"code": error["code"], "message": error.get("message"), "details": error.get("details")}
    return h.stage("refuse: " + label, check)


def body_standard(h):
    fx = setup(h, "drive replace", other=True)
    devices = fx["devices"]
    base = {"referenceHardwarePath": devices + REF, "targetHardwarePaths": [devices + T1, devices + T2], "acknowledgeReplace": True}
    before = h.report["before"] = h.stage("capture the fixture before the replacement", lambda: state(h, fx, (REF, T1, T2)))
    require(before["drives"][T1]["parameters"][fx["parameter"]] != before["drives"][REF]["parameters"][fx["parameter"]], "The reference does not differ from T1 in %s" % fx["parameter"])
    require(main_input(before["drives"][T1]["telegrams"])[0]["number"] != 20 and main_input(before["drives"][REF]["telegrams"])[0]["number"] == 20, "Telegram fixture differs")

    refusals = h.report["refusals"] = {}
    refusals["notAcknowledged"] = refuse(h, "no acknowledgeReplace", {k: v for k, v in base.items() if k != "acknowledgeReplace"}, "ReplaceNotAcknowledged")
    refusals["referenceAsTarget"] = refuse(h, "the reference among the targets", {**base, "targetHardwarePaths": [devices + T1, devices + REF]}, "InvalidRequest")
    refusals["differentHeadModule"] = refuse(h, "a target of another G120C article", {**base, "targetHardwarePaths": [devices + T1, devices + OTHER]}, "ReplaceTargetMismatch")
    # The reference's telegram 20 is larger than the targets' main telegram; at each target's start it overlaps the next drive's range.
    ref_main, _, _ = main_input(before["drives"][REF]["telegrams"])
    t1_main, t1_in, _ = main_input(before["drives"][T1]["telegrams"])
    _, t2_in, _ = main_input(before["drives"][T2]["telegrams"])
    h.report["overlapPrediction"] = {"t1Input": t1_in, "t2Input": t2_in, "referenceInputBytes": ref_main["inputBytes"], "targetInputBytes": t1_main["inputBytes"]}
    require(t1_in < t2_in < t1_in + ref_main["inputBytes"], "The fixture does not predict an overlap: %s" % h.report["overlapPrediction"])
    refusals["addressOverlap"] = refuse(h, "the reference's telegram set overlapping other I/O", {**base, "telegrams": "reference", "acceptAddressChange": True,
                                                                                                   "acknowledgedTags": []}, "AddressConflict")
    error, prepared = outcome(h, "change_prepare", {"kind": KIND, "payload": {**base, "targetHardwarePaths": [devices + OTHER], "allowDifferentHeadModule": True}})
    h.report["allowDifferentHeadModule"] = {"error": error} if error else {"targets": [{k: t.get(k) for k in ("devicePath", "headModuleType", "differentHeadModule")}
                                                                                     for t in (prepared.get("preview") or prepared)["driveReplace"]["targets"]], "applied": False}

    payload = {**base, "compareParameters": [fx["parameter"]]}
    prepared = h.prepare(KIND, payload)
    preview = (prepared.get("preview") or prepared)["driveReplace"]
    targets = preview["targets"]
    require([t["delete"] for t in targets] == [devices + T1, devices + T2] and all(t["recreateFrom"] == devices + REF for t in targets), "Preview targets: %s" % targets)
    require(all(t["affectedAddresses"]["current"] and not t["affectedAddresses"]["changed"] for t in targets), "Preview addresses: %s" % [t["affectedAddresses"] for t in targets])
    referenced = sorted(r["path"].rsplit("/", 1)[1] for t in targets for r in t["affectedAddresses"]["referencedTags"])
    require(referenced == ["T1Control", "T1Status", "T2Status"], "Referenced tags in the preview: %s" % referenced)
    h.report["preview"] = {"changeId": prepared["changeId"], "targets": [{k: t[k] for k in ("devicePath", "delete", "recreateFrom", "renameTo", "notRestored", "affectedAddresses")} for t in targets],
                           "restoreItems": [[r["item"] for r in t["restore"]] for t in targets], "warnings": (prepared.get("preview") or prepared).get("warnings")}
    applied = h.apply_prepared(KIND, prepared)
    rows = [r for r in applied["readbacks"] if r["role"] == "drive-replace-readback"]
    require(len(rows) == 1, "Expected one drive-replace-readback")
    result = rows[0]["replace"]
    require([t["outcome"] for t in result["outcomes"]] == ["replaced", "replaced"] and result["reference"]["unchanged"] and result["masterCopy"]["deleted"]
            and not result["masterCopy"]["nameStillListed"], "Readback: %s" % {k: result[k] for k in ("outcomes", "reference", "masterCopy")})
    require(all(p["equal"] for p in result["parameters"]) and len(result["parameters"]) == 2, "Parameters: %s" % result["parameters"])
    require("configured_hardware_preservation_verified" in applied["stages"], "Stages: %s" % applied["stages"])
    h.report["replace"] = {"changeId": prepared["changeId"], "readback": result, "stages": applied["stages"],
                           "compile": {"notCompiled": [x.get("target") for x in (applied.get("compile") or {}).get("notCompiled") or []],
                                       "errorCount": (applied.get("compile") or {}).get("errorCount")}}

    h.report["verified"] = h.stage("hardware_inspect, drive_observe, software_inspect and device_inventory read the targets back", lambda: read_back(h, fx, before))
    restore_and_compare(h, fx, prepared, before)


def restore_and_compare(h, fx, prepared, before):
    restored = h.stage("restore the replacement from its checkpoint", lambda: h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]}))
    require(restored["state"] == "restored" and "configured_hardware_recovery_verified" in restored["stages"], "Restore: %s" % restored["stages"])
    back = h.stage("read the restored fixture", lambda: state(h, fx, (REF, T1, T2)))
    require(back["inventory"] == before["inventory"] and back["drives"] == before["drives"] and back["network"] == before["network"] and back["tags"] == before["tags"], "The restored project differs from the state before the replacement")
    h.report["restored"] = {"state": restored["state"], "stages": restored["stages"]}


def read_back(h, fx, before):
    """Independent reads after a replacement: each target's identity and telegrams equal to before, the parameter equal to the
    reference's, the reference, PLC tags, master copies and device inventory unchanged; system constant changes reported."""
    after = state(h, fx, (REF, T1, T2))
    for name in (T1, T2):
        require(after["network"][name] == before["network"][name], "%s network identity differs: %s vs %s" % (name, after["network"][name], before["network"][name]))
        require(after["drives"][name]["telegrams"] == before["drives"][name]["telegrams"], "%s telegrams differ: %s" % (name, after["drives"][name]["telegrams"]))
        require(after["drives"][name]["parameters"][fx["parameter"]] == before["drives"][REF]["parameters"][fx["parameter"]], "%s %s differs from the reference" % (name, fx["parameter"]))
    require(after["network"][REF] == before["network"][REF] and after["drives"][REF] == before["drives"][REF], "The reference changed")
    require(after["tags"] == before["tags"], "PLC tags changed: %s" % after["tags"])
    require(after["masterCopies"] == before["masterCopies"], "A master copy was left: %s" % after["masterCopies"])
    inventory = {p: r for p, r in after["inventory"].items() if r != before["inventory"].get(p)}
    missing = sorted(set(before["inventory"]) - set(after["inventory"]))
    require(not inventory and not missing, "device_inventory differs: changed %s, missing %s" % (inventory, missing))
    constants = {k: [before["constants"].get(k), v] for k, v in after["constants"].items() if before["constants"].get(k) != v}
    return {"targets": {n: {"network": after["network"][n], "telegrams": after["drives"][n]["telegrams"], "parameters": after["drives"][n]["parameters"]} for n in (T1, T2)},
            "systemConstantsChanged": constants, "systemConstantsMissing": sorted(set(before["constants"]) - set(after["constants"]))}


def body_identity(h):
    fx = setup(h, "drive replace identity", identity=True)
    devices = fx["devices"]
    before = h.report["before"] = h.stage("capture the fixture before the replacement", lambda: state(h, fx, (REF, T1, T2)))
    pad = fx["pad"]
    pad_number = pad["network"]["connectors"][0]["attributes"].get("PnDeviceNumber")
    _, pad_in, pad_out = main_input(pad["telegrams"])
    own = {}
    for name, (ip, pn_name) in IDENTITY.items():
        view = before["network"][name]
        _, start_in, start_out = main_input(before["drives"][name]["telegrams"])
        own[name] = {"Address": view["node"].get("Address"), "PnDeviceNameAutoGeneration": view["node"].get("PnDeviceNameAutoGeneration"),
                     "PnDeviceName": view["node"].get("PnDeviceName"), "PnDeviceNumber": view["connectors"][0]["attributes"].get("PnDeviceNumber"),
                     "input": start_in, "output": start_out}
        require(own[name]["Address"] == ip and own[name]["PnDeviceName"] == pn_name and own[name]["PnDeviceNameAutoGeneration"] is False,
                "%s does not carry its own identity: %s" % (name, own[name]))
        require(own[name]["PnDeviceNumber"] != pad_number and start_in != pad_in and start_out != pad_out, "%s shares a value with DrvPad: %s" % (name, own[name]))
    h.report["nonDefaultIdentity"] = {"targets": own, "freedByPad": {"Address": pad["network"]["node"].get("Address"), "PnDeviceNumber": pad_number, "input": pad_in, "output": pad_out}}

    prepared = h.prepare(KIND, {"referenceHardwarePath": devices + REF, "targetHardwarePaths": [devices + T1, devices + T2], "acknowledgeReplace": True,
                                "compareParameters": [fx["parameter"]]})
    applied = h.apply_prepared(KIND, prepared)
    rows = [r for r in applied["readbacks"] if r["role"] == "drive-replace-readback"]
    require(len(rows) == 1, "Expected one drive-replace-readback")
    result = rows[0]["replace"]
    require([t["outcome"] for t in result["outcomes"]] == ["replaced", "replaced"] and result["reference"]["unchanged"] and result["masterCopy"]["deleted"],
            "Readback: %s" % {k: result[k] for k in ("outcomes", "reference", "masterCopy")})
    writes = {}
    for target in result["targets"]:
        restore = {r["item"]: r for r in target["restore"]}
        writes[target["devicePath"]] = {item: restore.get(item) for item in IDENTITY_WRITES}
        require(all((restore.get(item) or {}).get("result") == "written" for item in IDENTITY_WRITES), "Identity not written for %s: %s" % (target["devicePath"], writes[target["devicePath"]]))
        require(not target["identity"].get("mismatches"), "Identity read back differs for %s: %s" % (target["devicePath"], target["identity"].get("mismatches")))
    require(all(p["equal"] for p in result["parameters"]) and len(result["parameters"]) == 2, "Parameters: %s" % result["parameters"])
    h.report["replace"] = {"changeId": prepared["changeId"], "identityWrites": writes, "readback": result, "stages": applied["stages"]}
    h.report["verified"] = h.stage("hardware_inspect, drive_observe, software_inspect and device_inventory read the written identity back", lambda: read_back(h, fx, before))
    restore_and_compare(h, fx, prepared, before)


def body_qualification(h):
    fx = setup(h, "drive replace fault")
    devices = fx["devices"]
    before = state(h, fx, (REF, T1, T2))
    prepared = h.prepare(KIND, {"referenceHardwarePath": devices + REF, "targetHardwarePaths": [devices + T1, devices + T2], "acknowledgeReplace": True})
    dispatch = {"kind": KIND, "changeId": prepared["changeId"], "state": "dispatching", "expectedFailure": True}
    h.report["mutations"].append(dispatch)

    def failing():
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        require(result.get("isError") is True, "The injected failure did not fail the change")
        error = (result.get("structuredContent") or {}).get("error") or {}
        require(error.get("code") == "DriveReplaceIncomplete", "Error: %s" % error)
        return error
    error = h.stage("apply with a failure injected after deleting the second target", failing)
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    require(status["state"] == "recovery_required", "State after the injected failure: %s" % status["state"])
    details = next((r["details"] for r in status.get("readbacks", []) if r.get("role") == "failure-details"), None) or (error.get("details") or {})
    require([t["outcome"] for t in details["targets"]] == ["replaced", "failed"] and details["targets"][1]["stage"] == "delete"
            and details["cause"]["code"] == "QualificationFaultInjected", "Details: %s" % {k: details.get(k) for k in ("targets", "cause")})
    require(details["masterCopy"]["deleted"] and not details["masterCopy"]["nameStillListed"], "Master copy after failure: %s" % details.get("masterCopy"))
    partial = sorted(p for p, r in hardware(h).items() if r["kind"] == "device")
    require(devices + T1 in partial and devices + T2 not in partial and devices + REF in partial, "Partial devices: %s" % partial)
    require(master_copies(h) == before["masterCopies"], "A master copy was left after the failure")
    restored = h.stage("restore the failed replacement from its checkpoint", lambda: h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]}))
    dispatch["state"] = "restored"
    back = state(h, fx, (REF, T1, T2))
    require(back["inventory"] == before["inventory"] and back["network"] == before["network"] and back["drives"] == before["drives"] and back["tags"] == before["tags"]
            and back["masterCopies"] == before["masterCopies"], "The restored project differs from the state before the failed replacement")
    require("configured_hardware_recovery_verified" in restored["stages"], "Restore stages: %s" % restored["stages"])
    h.report["injectedFailure"] = {"changeId": prepared["changeId"], "error": {k: error.get(k) for k in ("code", "message")}, "details": details,
                                   "partialDevices": partial, "restored": {"state": restored["state"], "stages": restored["stages"]}}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--qualification-worker", type=Path, help="A worker built with -p:DriveReplaceQualification=true, for run B")
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--skip-standard", action="store_true", help="Skip run A")
    parser.add_argument("--skip-identity", action="store_true", help="Skip run C")
    args = parser.parse_args()
    args.runner = __file__
    if not args.skip_standard:
        Harness(args, "dr_", "#372 drive_replace_from_reference with SINAMICS G120C PN drives in one owned scratch CPU 1511-1 PN", LIMITATIONS, []).run(body_standard)
    if not args.skip_identity:
        Harness(args, "di_", "#372 drive_replace_from_reference writes non-default target identity (IP, PROFINET name and number, telegram start addresses)",
                LIMITATIONS, []).run(body_identity)
    if args.qualification_worker:
        os.environ["TIAMCP_DRIVE_REPLACE_FAIL_AFTER_DELETE"] = "2"
        args.worker = args.qualification_worker
        Harness(args, "dq_", "#372 drive_replace_from_reference injected failure (DriveReplaceQualification build)", LIMITATIONS, []).run(body_qualification)
