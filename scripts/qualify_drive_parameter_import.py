"""Qualify #359 natively: drive_parameter_import_preview hands rows of synthetic exports to drive_parameter_set on a G120C PN.

One SINAMICS G120C PN is added to an owned scratch CPU 1511-1 PN and compiled with save (as qualify_drives.py does). The two
synthetic exports of fixtures/drive-parameter-import (a Compare Drives CSV with a reference and a drive column, and a
user-defined list ZIP; their parameter numbers exist on a G120C) are uploaded through artifact_upload_*. For each, the
preview runs without a target (a skeleton hand-off, nothing claimed), then with the drive object as target (read-only
pre-check through drive_observe and a complete hand-off). The hand-off's changePrepare arguments go to change_prepare
unchanged and are applied with checkpoint, device compile (the drive listed under notCompiled) and save; drive_observe
reads every written value back, and a second preview reports those rows unchanged. Multi-column ambiguity is refused.

These are not genuine TIA Portal or STARTER exports: Compare drives and user-defined list exports are produced in the TIA
UI, which this runner cannot drive. Qualification against genuine exports stays open until a maintainer supplies them.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
from pathlib import Path

from library_native_harness import Harness, require
from qualify_drives import DEVICE, add_drive, drive_receipt, handle, observe

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "fixtures" / "drive-parameter-import"
INPUTS = [FIXTURES / "native-g120c-compare-drives.csv", FIXTURES / "native-g120c-user-defined-list.zip"]
LIMITATIONS = [
    "The exports are synthetic files written for this repository with parameter numbers of a G120C PN, not genuine TIA Portal "
    "Compare drives / user-defined list or STARTER exports; the TIA UI that produces those cannot be driven here. Qualification "
    "against genuine exports needs files supplied by a maintainer.",
    "One SINAMICS G120C PN added to an owned scratch CPU 1511-1 PN; floating-point setpoint and ramp parameters of drive data set 0 only.",
    "Offline engineering values only; no online values, download or RAM-to-ROM.",
]


def upload(h, path):
    data = path.read_bytes()

    def run():
        started = h.tool("artifact_upload_begin", {"fileName": path.name, "expectedBytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        h.tool("artifact_upload_chunk", {"uploadRef": started["uploadRef"], "offset": 0, "data": base64.b64encode(data).decode("ascii")})
        return h.tool("artifact_upload_commit", {"uploadRef": started["uploadRef"]})["artifactRef"]
    return h.stage("upload " + path.name, run)


def summary(preview):
    """What the evidence keeps of a preview: source digest, parse digest, rows, skips, target statuses and the hand-off."""
    target = preview.get("target")
    return {"source": preview["source"], "format": preview["format"], "encoding": preview["encoding"], "selectedAxis": preview["selectedAxis"],
            "digest": preview["digest"], "summary": preview["summary"], "rows": [{k: r[k] for k in ("name", "value", "rawValue", "sourceRow", "unit")} for r in preview["rows"]],
            "skipped": [{k: s[k] for k in ("row", "category", "name")} for s in preview["skipped"]], "warnings": preview["warnings"],
            "targetChecked": preview["targetChecked"],
            "target": None if target is None else {"statusCounts": target["statusCounts"], "identity": target["identity"], "warnings": target["warnings"],
                                                   "rows": [{k: r.get(k) for k in ("name", "status", "type", "current", "converted", "reason")} for r in target["rows"]]},
            "handoff": preview.get("handoff")}


def reads_back(text, value, type_name):
    """Whether drive_observe's value text equals the written JSON value (floating point compared as numbers)."""
    if type_name in ("System.Single", "System.Double"):
        return text is not None and float(text) == float(value)
    return text == str(value)


def import_and_apply(h, label, ref, upload_ref, arguments):
    preview = "drive_parameter_import_preview"
    skeleton = h.stage(label + ": preview without a target", lambda: h.tool(preview, {"uploadRef": upload_ref, "handoff": True, **arguments}))
    require(skeleton["targetChecked"] is False and skeleton["target"] is None and skeleton["handoff"]["complete"] is False and skeleton["nativeWrite"] is False,
            "A preview without a target claimed a check or a complete hand-off")
    targeted = h.stage(label + ": preview with the drive object as target", lambda: h.tool(preview, {"uploadRef": upload_ref, "handoff": True, **arguments, **ref}))
    handoff = targeted["handoff"]
    require(targeted["targetChecked"] is True and handoff["complete"] is True, "The target pre-check gave no complete hand-off: %s" % handoff)
    require(targeted["digest"] == skeleton["digest"], "The parse digest changed between the two previews")
    rows = handoff["changePrepare"]["payload"]["parameters"]
    statuses = {r["name"]: r for r in targeted["target"]["rows"]}
    require(all(statuses[r["name"]]["status"] == "ready" for r in rows) and len(rows) == len(targeted["rows"]),
            "Not every imported row is ready on the G120C: %s" % targeted["target"]["rows"])
    prepared = h.prepare("drive_parameter_set", handoff["changePrepare"]["payload"]) if handoff["changePrepare"]["kind"] == "drive_parameter_set" else None
    require(prepared is not None and [c["name"] for c in prepared["preview"]["parameterChanges"]] == [r["name"] for r in rows],
            "change_prepare did not take the hand-off rows unchanged")
    applied = h.apply_prepared("drive_parameter_set", prepared)
    compiled = h.stage(label + ": the device compile lists the drive as not compiled", lambda: drive_receipt(applied))
    numbers = sorted({int(r["name"][1:].split("[")[0].split(".")[0]) for r in rows})

    def read_back():
        objects = [o for o in observe(h, ref["hardwarePath"], parameterNumbers=numbers)["drives"][0]["driveObjects"] if handle(o) == {k: v for k, v in ref.items() if k != "hardwarePath"}]
        require(len(objects) == 1, "The drive object is not listed once")
        values = {p["name"]: p["value"] for p in objects[0]["snapshot"]["parameters"]}
        result = {}
        for row in rows:
            require(reads_back(values[row["name"]].get("text"), row["value"], statuses[row["name"]]["type"]), "%s reads %s, not %s" % (row["name"], values[row["name"]], row["value"]))
            result[row["name"]] = values[row["name"]]
        return result
    readback = h.stage(label + ": drive_observe reads every written value back", read_back)
    again = h.stage(label + ": a second preview reports the written rows unchanged", lambda: h.tool(preview, {"uploadRef": upload_ref, "handoff": True, **arguments, **ref}))
    require(all(r["status"] == "unchanged" for r in again["target"]["rows"]) and again["handoff"]["complete"] is False, "The second preview still proposes writes: %s" % again["target"]["rows"])
    return {"skeleton": summary(skeleton), "targeted": summary(targeted), "changeId": prepared["changeId"], "parameterChanges": prepared["preview"]["parameterChanges"],
            "applied": {"stages": applied["stages"], "readbacks": applied.get("readbacks")}, "compile": compiled, "readback": readback,
            "afterwards": summary(again)}


def body(h):
    h.owned_scratch("drive parameter import")
    h.watch_owned_tia()
    add_drive(h)
    h.apply("project_compile", {})
    observed = h.stage("drive_observe after compile and save", lambda: observe(h))
    require(len(observed["drives"]) == 1 and observed["drives"][0]["driveObjects"], "Expected one drive with drive objects: %s" % observed["drives"])
    drive = observed["drives"][0]
    ref = {"hardwarePath": drive["hardwarePath"], **handle(drive["driveObjects"][0])}
    h.report["driveObject"] = ref
    h.report["sources"] = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size, "genuineExport": False} for p in INPUTS]

    compare = upload(h, INPUTS[0])
    error = h.stage("refuse the two-column Compare Drives CSV without a selection",
                    lambda: h.call_error("drive_parameter_import_preview", {"uploadRef": compare}))
    require(error.get("code") == "DriveImportAxisAmbiguous", "Expected DriveImportAxisAmbiguous: %s" % error)
    h.report["ambiguous"] = error
    h.report["compareDrives"] = import_and_apply(h, "Compare Drives CSV", ref, compare, {"sourceDriveName": DEVICE})
    udl = upload(h, INPUTS[1])
    h.report["userDefinedList"] = import_and_apply(h, "user-defined list ZIP", ref, udl, {"format": "userDefinedListJson"})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    args.host_args = ("--toolsets", "core,reviews")
    Harness(args, "di_", "#359 drive_parameter_import_preview hand-off to drive_parameter_set on a SINAMICS G120C PN in one owned scratch CPU 1511-1 PN",
            LIMITATIONS, INPUTS).run(body)
