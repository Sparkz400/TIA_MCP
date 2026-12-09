"""Qualify the IO address band tools of #370 (part 3) natively: drive_io_address_band_plan and drive_address_band_move in an
owned scratch CPU 1511-1 PN project with three SINAMICS G120C PN drives.

Fixture: the scratch CPU's PROFINET interface and three G120C PN (the newest catalog entry with a firmware suffix) join one
subnet and the CPU's new IO system (D1, D2, D3 in that order, so TIA assigns their telegram addresses one after another). Two
central DI 16x24VDC modules are plugged into the CPU's rail. DI_A is set onto D2's main telegram input bytes with
hardware_address_set (whose own collision check reads DeviceItem.Addresses only, so it does not see the Startdrive telegram
range): a forced overlap, if TIA Portal accepts it. On 9 December TIA Portal V21 refused that write itself ("address already
in use", next free address named) and the change was restored, so a configured overlap cannot be produced through Openness on
one IO system and the overlap listing is covered offline. DI_B is set to 520, inside the area the drives are later moved to, so
the address space there is fragmented. A PLC tag D1Status sits on D1's main telegram input.

Run A (the standard Debug worker): the plan lists every range (and, if the forced overlap was accepted, the DI_A/D2 overlap and
D2 as a conflicting drive); for D1..D3 at alignment 16 from byte 512 it proposes inputs at 528 (skipping DI_B) and outputs at
512 with one start per telegram address. Typed refusals change nothing: no acceptAddressChange, the tag not acknowledged, a
stale expectedStartAddress, a start on DI_B, two outputs trading places (a cycle), a PROFIsafe telegram. Then the plan's
payload is applied (checkpoint, compile, save); its readback, drive_observe, software_inspect and a second plan show every
telegram at its planned start, DI_A and DI_B unchanged, no overlap and the tag unchanged. change_restore returns the band and
drive_observe to the state before. A second change then moves D2's output away and D1's output onto D2's start in one payload
listed in the wrong order; the write order moves D2 first; it is restored as well. (A restore reopens the checkpoint's copy of
the project, so a change applied before an earlier restore cannot be restored afterwards: ProjectChanged.)

Run B (an AddressBandQualification=true worker build, --qualification-worker): with TIAMCP_ADDRESS_BAND_FAIL_AT_MOVE=2 a
three-move change fails before its second write: AddressMovePartial with per-move outcomes, recovery_required, and
change_restore returns the band to its state before the change.
"""
from __future__ import annotations

import argparse
import os
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change
from qualify_device_copy import g120c, interface, outcome
from qualify_drive_replace import add_drive
from qualify_hardware_families import FAMILIES, candidates

KIND = "drive_address_band_move"
PLAN = "drive_io_address_band_plan"
DRIVES = ("D1", "D2", "D3")
TABLE = "BandTags"
LIMITATIONS = [
    "SINAMICS G120C PN drives (main telegram 1) in owned scratch CPU 1511-1 PN V4.1 projects; other drive families, several telegrams per drive object and "
    "drives on several PLCs are not claimed.",
    "Startdrive drives expose no device compile service: every compile lists the drives under notCompiled, so 'compiles' means the PLC station compiles "
    "with the moved telegram addresses.",
    "The injected failure exists only in an AddressBandQualification=true worker build (run B); the shipped worker has none.",
    "No technology object is connected to a drive (TechnologyObjectConnected is covered offline only); no safety telegram (SafetyBoundary refuses it before any read).",
    "Offline engineering only; no download, commissioning or online access. Drive restart and safety-parameter copy of #370 need a real drive and are not part of this run.",
]


def band(h, **arguments):
    return h.tool(PLAN, {"maxItems": 2000, **arguments})


def ranges(view):
    """key -> (ioType, start, lengthBits) of every band row: the state the refusals and restores are compared with."""
    return {r["key"]: (r["ioType"], r["startAddress"], r["lengthBits"]) for r in view["ranges"]}


def drive_rows(view, device):
    return {r["ioType"]: r for r in view["ranges"] if r["source"] == "Telegram.Addresses" and r["devicePath"] == device and r["telegram"] == "MainTelegram"}


def telegrams(h, devices):
    """drive_observe's main telegram start addresses per drive: an independent read beside the band tool."""
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [922]})
    require(error is None, "drive_observe failed: %s" % error)
    rows = {}
    for drive in result["drives"]:
        device = drive["hardwarePath"].split("/items/")[0]
        if device not in devices:
            continue
        for obj in drive["driveObjects"]:
            for t in obj["snapshot"]["telegrams"]:
                rows[(device, t["id"])] = {a["id"]: (a.get("startAddress"), a.get("length")) for a in t["addresses"]}
    return rows


def move(row, start):
    handle = {k: row[k] for k in ("driveObjectIndex", "driveObjectNumber") if k in row}
    return {"hardwarePath": row["hardwarePath"], **handle, "telegram": row["telegram"], "address": row["address"],
            "expectedStartAddress": row["startAddress"], "startAddress": start}


def plug_di(h, rail, name, position):
    entries = candidates(h.tool("hardware_catalog_search", {"filter": FAMILIES["DI"]["filter"], "maxItems": 500}), "DI")
    for entry in entries:
        payload = {"hardwarePath": rail, "typeIdentifier": entry["typeIdentifier"], "name": name, "positionNumber": position}
        error, prepared = outcome(h, "change_prepare", {"kind": "hardware_plug", "payload": payload, "includeDetails": True})
        if error is None:
            h.apply_prepared("hardware_plug", prepared)
            return entry["typeIdentifier"]
        require(error.get("code") == "IncompatibleHardware", "hardware_plug of %s failed: %s" % (entry["typeIdentifier"], error))
    raise AssertionError("No compatible DI 16x24VDC module in the installed catalog")


def module_input(view, module):
    rows = [r for r in view["ranges"] if r["source"] == "DeviceItem.Addresses" and r["ioType"] == "Input" and (r["path"] == module or r["path"].startswith(module + "/"))]
    require(len(rows) == 1, "Expected one input range under %s: %s" % (module, rows))
    return rows[0]


def set_module(h, plc, row, start):
    change(h, "hardware_address_set", {"hardwarePath": row["path"], "ioType": "Input", "oldStartAddress": row["startAddress"], "startAddress": start}, {"plcPath": plc})


def refuse(h, label, payload, code):
    """A refused preparation leaves every range of the band where it was."""
    def check():
        before = ranges(band(h))
        error, _ = outcome(h, "change_prepare", {"kind": KIND, "payload": payload, "includeDetails": True})
        require(error and error.get("code") == code, "Expected %s, observed %s" % (code, error))
        require(ranges(band(h)) == before, "A refused preparation changed the band")
        return {"code": error["code"], "message": error.get("message"), "details": error.get("details")}
    return h.stage("refuse: " + label, check)


def setup(h, label):
    plc = h.owned_scratch(label)
    h.watch_owned_tia()
    root = "/projects/%s" % h.tool("tia_session_status")["projects"][0]["name"]
    devices = root + "/devices/"
    drive_type = h.report["driveType"] = g120c(h)
    controller = interface(h, devices + "ScratchStation")
    change(h, "network_configure", {"hardwarePath": controller["path"], "nodeName": controller["network"]["nodes"][0]["name"], "subnetName": "DriveNet",
                                    "attributes": {"Address": "192.0.2.10", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    controller = interface(h, devices + "ScratchStation")["path"]
    for n, name in enumerate(DRIVES):
        add_drive(h, root, name, drive_type, "192.0.2.%d" % (21 + n), plc, controller, n == 0)
    inventory = h.tool("project_inventory", {"maxItems": 2000})
    rails = [item for item in inventory["hardware"] if item["positionNumber"] == 0 and item["path"].count("/items/") == 1 and item["path"].startswith(devices + "ScratchStation/")]
    require(len(rails) == 1, "Expected one central rail: %s" % rails)
    h.report["diType"] = plug_di(h, rails[0]["path"], "DI_A", 2)
    plug_di(h, rails[0]["path"], "DI_B", 3)
    modules = {m["name"]: m["path"] for m in h.tool("project_inventory", {"maxItems": 2000})["hardware"] if m["name"] in ("DI_A", "DI_B")}
    return {"plc": plc, "root": root, "devices": devices, "modules": modules}


def body_standard(h):
    fx = setup(h, "address band")
    devices, plc = fx["devices"], fx["plc"]
    paths = [devices + d for d in DRIVES]
    clean = h.report["bandClean"] = h.stage("plan: the band after the fixture", lambda: band(h))
    rows = {d: drive_rows(clean, devices + d) for d in DRIVES}
    require(all(set(r) == {"Input", "Output"} for r in rows.values()), "Each drive needs a main telegram input and output: %s" % rows)
    require(all(r["ownerResolved"] for d in DRIVES for r in rows[d].values()), "Drive telegram owners are unresolved: %s" % rows)
    require(not clean["overlaps"], "The fixture overlaps before forcing: %s" % clean["overlaps"])
    d2_in = rows["D2"]["Input"]["startAddress"]

    # Forced overlap: DI_A onto D2's input bytes through hardware_address_set, whose own check reads DeviceItem.Addresses only.
    # TIA Portal itself may refuse the write; that is recorded, the failed change is restored, and the run goes on with the
    # fragmented band (DI_B at 520).
    di_a = module_input(clean, fx["modules"]["DI_A"])
    forced = {"target": d2_in}

    def force():
        payload = {"hardwarePath": di_a["path"], "ioType": "Input", "oldStartAddress": di_a["startAddress"], "startAddress": d2_in}
        prepared = h.tool("change_prepare", {"kind": "hardware_address_set", "payload": payload, "plcPath": plc})
        dispatch = {"kind": "hardware_address_set", "changeId": prepared["changeId"], "state": "dispatching", "expectedFailure": "possible"}
        h.report["mutations"].append(dispatch)
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        if result.get("isError") is not True:
            dispatch["state"] = "applied"
            forced["applied"] = True
            return forced
        error = (result.get("structuredContent") or {}).get("error") or {}
        forced.update(applied=False, code=error.get("code"), message=error.get("message"), state=(error.get("details") or {}).get("state"))
        restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
        require(restored["state"] == "restored", "Restoring the refused overlap: %s" % restored.get("state"))
        dispatch["state"] = "restored"
        forced["restored"] = restored["state"]
        require(ranges(band(h)) == ranges(clean), "The band after restoring the refused overlap differs from the band before")
        return forced
    h.stage("force an overlap: DI_A onto D2's input", force)
    h.report["forcedOverlap"] = forced
    di_b = module_input(band(h), fx["modules"]["DI_B"])
    set_module(h, plc, di_b, 520)

    change(h, "tag_table_create", {"tagTableName": TABLE}, {"plcPath": plc})
    change(h, "tag_create", {"items": [{"tagTableName": TABLE, "name": "D1Status", "dataTypeName": "Word", "logicalAddress": "%%IW%d" % rows["D1"]["Input"]["startAddress"]}]}, {"plcPath": plc})
    before = h.report["bandBefore"] = h.stage("plan: overlaps and the proposal for D1..D3", lambda: band(h, plcPath=plc, driveHardwarePaths=paths, alignment=16, searchStart=512))
    before_ranges = ranges(before)
    before_telegrams = telegrams(h, paths)
    if forced.get("applied"):
        require(len(before["overlaps"]) == 1 and before["conflictingDrives"] == [devices + "D2"], "The forced overlap is not listed: %s" % before["overlaps"])
    proposal = before["proposal"]
    require(proposal["Input"]["status"] == "found" and proposal["Input"]["start"] == 528 and proposal["Output"]["status"] == "found" and proposal["Output"]["start"] == 512,
            "Proposal: %s" % proposal)
    payload = before["changePayload"]
    require(payload and len(payload["moves"]) == 6, "Change payload: %s" % payload)

    refusals = h.report["refusals"] = {}
    refusals["notAccepted"] = refuse(h, "no acceptAddressChange", payload, "AddressChangeNotAccepted")
    refusals["tagNotAcknowledged"] = refuse(h, "D1Status not acknowledged", {**payload, "acceptAddressChange": True}, "AddressReferenced")
    tag_path = refusals["tagNotAcknowledged"]["details"]["referencedTags"][0]["path"]
    accepted = {**payload, "acceptAddressChange": True, "acknowledgedTags": [tag_path]}
    stale = [dict(m) for m in payload["moves"]]
    stale[0]["expectedStartAddress"] += 2
    refusals["stale"] = refuse(h, "a stale expectedStartAddress", {**accepted, "moves": stale}, "ExpectedValueMismatch")
    refusals["onModule"] = refuse(h, "D3's input onto DI_B", {"moves": [move(rows["D3"]["Input"], 520)], "acceptAddressChange": True}, "AddressBandConflict")
    refusals["cycle"] = refuse(h, "D1 and D2 outputs trading places", {"moves": [move(rows["D1"]["Output"], rows["D2"]["Output"]["startAddress"]),
                                                                                  move(rows["D2"]["Output"], rows["D1"]["Output"]["startAddress"])], "acceptAddressChange": True}, "AddressBandConflict")
    safety = move(rows["D3"]["Input"], 900)
    safety["telegram"] = "SafetyTelegram"
    refusals["safety"] = refuse(h, "a PROFIsafe telegram", {"moves": [safety], "acceptAddressChange": True}, "SafetyBoundary")
    require("cycle" in refusals["cycle"]["message"], "The trading places refusal is not the cycle: %s" % refusals["cycle"]["message"])

    prepared = h.prepare(KIND, accepted)
    preview = (prepared.get("preview") or prepared)["addressBandMove"]
    require(len(preview["moves"]) == 6 and [t["path"] for t in preview["referencedTags"]] == [tag_path], "Preview: %s" % {k: preview[k] for k in ("moves", "referencedTags")})
    if forced.get("applied"):
        require(preview["overlapsResolvedByMove"], "The preview does not resolve the forced overlap")
    applied = h.apply_prepared(KIND, prepared)
    rows_back = [r for r in applied["readbacks"] if r["role"] == "drive-address-band-readback"]
    require(len(rows_back) == 1 and not rows_back[0]["band"]["mismatches"] and not rows_back[0]["band"]["conflictsAfter"], "Readback: %s" % rows_back)
    h.report["move"] = {"changeId": prepared["changeId"], "preview": preview, "readback": rows_back[0]["band"], "stages": applied["stages"],
                        "compile": {"errorCount": (applied.get("compile") or {}).get("errorCount"), "notCompiled": [x.get("target") for x in (applied.get("compile") or {}).get("notCompiled") or []]}}

    def verify():
        after = band(h, plcPath=plc)
        layout = {r["key"]: r["plannedStartAddress"] for r in before["layout"]}
        got = ranges(after)
        for key, start in layout.items():
            require(got[key][1] == start, "%s is at %s, not %s" % (key, got[key][1], start))
        unchanged = {k: v for k, v in before_ranges.items() if k not in layout}
        require(all(got.get(k) == v for k, v in unchanged.items()), "Other ranges changed: %s" % {k: (v, got.get(k)) for k, v in unchanged.items() if got.get(k) != v})
        require(not after["overlaps"], "Overlaps after the move: %s" % after["overlaps"])
        observed = telegrams(h, paths)
        for d in DRIVES:
            for io in ("Input", "Output"):
                key = rows[d][io]["key"]
                require(observed[(devices + d, "MainTelegram")][io][0] == layout[key], "drive_observe %s %s: %s" % (d, io, observed[(devices + d, "MainTelegram")]))
        tags = h.tool("software_inspect", {"plcPath": plc, "maxItems": 2000})["tagTables"]
        tag = [t for table in tags for t in table.get("tags") or [] if t["name"] == "D1Status"]
        require(len(tag) == 1 and tag[0]["logicalAddress"] == "%%IW%d" % rows["D1"]["Input"]["startAddress"], "D1Status changed: %s" % tag)
        return {"overlaps": after["overlaps"], "telegrams": {"%s %s" % k: v for k, v in observed.items()}, "tag": tag[0]}
    h.report["verified"] = h.stage("plan, drive_observe and software_inspect read the moved band back", verify)
    def restore(prepared_change, expected, label):
        """A restore reopens the checkpoint's copy of the project, so each change is restored right after it is checked."""
        restored = h.stage("restore " + label, lambda: h.tool("change_restore", {"changeId": prepared_change["changeId"], "previewHash": prepared_change["previewHash"]}))
        require(restored["state"] == "restored", "Restore: %s" % restored.get("state"))
        got = ranges(band(h, plcPath=plc))
        require(got == expected, "The band after restoring %s differs: %s" % (label, {k: (v, got.get(k)) for k, v in expected.items() if got.get(k) != v}))
        require(telegrams(h, paths) == before_telegrams, "drive_observe after restoring %s differs from before" % label)
        return {"state": restored["state"], "stages": restored["stages"]}
    h.report["restored"] = {"move": restore(prepared, before_ranges, "the band move")}

    # Order: D1's output onto D2's current output start and D2's output away, listed D1 first; D2 must be written first.
    target = rows["D2"]["Output"]["startAddress"]
    ordered = {"moves": [move(rows["D1"]["Output"], target), move(rows["D2"]["Output"], 1024)], "acceptAddressChange": True}
    second = h.prepare(KIND, ordered)
    second_preview = (second.get("preview") or second)["addressBandMove"]
    require(second_preview["writeOrder"] == [1, 0], "Write order: %s" % second_preview["writeOrder"])
    second_applied = h.apply_prepared(KIND, second)
    second_back = [r for r in second_applied["readbacks"] if r["role"] == "drive-address-band-readback"][0]["band"]
    require([m["index"] for m in second_back["moves"]] == [1, 0] and not second_back["mismatches"], "Ordered readback: %s" % second_back)
    observed = telegrams(h, paths)
    require(observed[(devices + "D1", "MainTelegram")]["Output"][0] == target and observed[(devices + "D2", "MainTelegram")]["Output"][0] == 1024,
            "drive_observe after the ordered move: %s" % observed)
    h.report["orderedMove"] = {"changeId": second["changeId"], "writeOrder": second_preview["writeOrder"], "readback": second_back}
    h.report["restored"]["ordered"] = restore(second, before_ranges, "the ordered move")


def body_qualification(h):
    fx = setup(h, "address band fault")
    devices, plc = fx["devices"], fx["plc"]
    view = band(h, plcPath=plc)
    rows = {d: drive_rows(view, devices + d) for d in DRIVES}
    before = ranges(view)
    payload = {"moves": [move(rows[d]["Input"], 2000 + 16 * n) for n, d in enumerate(DRIVES)], "acceptAddressChange": True}
    prepared = h.prepare(KIND, payload)
    dispatch = {"kind": KIND, "changeId": prepared["changeId"], "state": "dispatching", "expectedFailure": True}
    h.report["mutations"].append(dispatch)

    def failing():
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        require(result.get("isError") is True, "The injected failure did not fail the change")
        error = (result.get("structuredContent") or {}).get("error") or {}
        require(error.get("code") == "AddressMovePartial", "Error: %s" % error)
        return error
    error = h.stage("apply with a failure injected before the second write", failing)
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    require(status["state"] == "recovery_required", "State after the injected failure: %s" % status["state"])
    details = next((r["details"] for r in status.get("readbacks", []) if r.get("role") == "failure-details"), None) or (error.get("details") or {})
    require([m["outcome"] for m in details["moves"]] == ["moved", "failed", "skipped"] and details["cause"]["code"] == "QualificationFaultInjected", "Details: %s" % details)
    partial = ranges(band(h, plcPath=plc))
    first = details["moves"][0]["key"]
    require(partial[first][1] == details["moves"][0]["to"] and all(partial[m["key"]] == before[m["key"]] for m in details["moves"][1:]), "Partial band: %s" % partial)
    restored = h.stage("restore the partial move", lambda: h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]}))
    dispatch["state"] = "restored"
    require(ranges(band(h, plcPath=plc)) == before, "The restored band differs from the band before the partial move")
    h.report["injectedFailure"] = {"changeId": prepared["changeId"], "error": {k: error.get(k) for k in ("code", "message")}, "details": details,
                                   "restored": {"state": restored["state"], "stages": restored["stages"]}}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--qualification-worker", type=Path, help="A worker built with -p:AddressBandQualification=true, for run B")
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--skip-standard", action="store_true", help="Skip run A")
    args = parser.parse_args()
    args.runner = __file__
    if not args.skip_standard:
        Harness(args, "ab_", "#370 IO address bands: drive_io_address_band_plan and drive_address_band_move with SINAMICS G120C PN drives in one owned scratch CPU 1511-1 PN",
                LIMITATIONS, []).run(body_standard)
    if args.qualification_worker:
        os.environ["TIAMCP_ADDRESS_BAND_FAIL_AT_MOVE"] = "2"
        args.worker = args.qualification_worker
        Harness(args, "aq_", "#370 drive_address_band_move injected failure (AddressBandQualification build)", LIMITATIONS, []).run(body_qualification)
