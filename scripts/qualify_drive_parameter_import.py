"""Qualify #359 natively: drive_parameter_import_preview hands rows of drive parameter exports to drive_parameter_set.

Two SINAMICS G120C PN (TiaMcpDrive and TiaMcpDrive2) are added to an owned scratch CPU 1511-1 PN and compiled with save.
The catalog entry is the newest installed G120C PN whose type identifier carries a /<firmware> suffix.

Default (synthetic exports of fixtures/drive-parameter-import, written for this repository):
- a Compare Drives CSV with a reference column and one value column per drive is refused without a selection, then
  previewed with targets (one column per drive): each drive object is pre-checked read-only and the hand-off is one
  batched drive_parameter_set payload (items, one per drive), applied unchanged through change_prepare/change_apply;
- a user-defined list ZIP is previewed against TiaMcpDrive and a code-page-1252 STARTER CSV against TiaMcpDrive2,
  each without a target (skeleton) and with one (complete hand-off), and applied unchanged;
- drive_observe reads every written value back and a second preview reports the written rows unchanged.

--export-instructions PATH (with the default mode) keeps the saved scratch project as a fixture for genuine exports and
writes PATH: which project to open in the TIA Portal editor and which two exports to save.

--genuine-exports DIR reads the exports a person saved from that fixture in the TIA editor (compare-drives.csv and
UserDefinedList.json or .zip; optional compare-drives.de.csv from a German user interface) and applies them to a fresh
scratch project with the same two drive names. Value columns are matched to drives by name; a column that is too large
for one batch is handed off page by page.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
from pathlib import Path

from compilation_evidence import require_clean_compile
from library_native_harness import Harness, require

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "fixtures" / "drive-parameter-import"
DRIVES = ("TiaMcpDrive", "TiaMcpDrive2")
PREVIEW = "drive_parameter_import_preview"
SYNTHETIC = {"compare": FIXTURES / "native-g120c-compare-drives-two-drives.csv", "udl": FIXTURES / "native-g120c-user-defined-list.zip",
             "starter": FIXTURES / "native-g120c-starter.csv"}
LIMITATIONS = [
    "Two SINAMICS G120C PN added to an owned scratch CPU 1511-1 PN, not connected to its IO system; floating-point setpoint and ramp "
    "parameters of drive data set 0; offline engineering values only (no online values, download or RAM-to-ROM).",
    "The drives are never compiled: Startdrive exposes no device compile service, so every device compile lists them under notCompiled.",
]
SYNTHETIC_LIMITATION = ("The exports are synthetic files written for this repository from the documented column rules, not genuine TIA Portal "
                        "Compare drives / user-defined list or SCOUT/STARTER exports.")


def upload(h, path):
    data = path.read_bytes()

    def run():
        started = h.tool("artifact_upload_begin", {"fileName": path.name, "expectedBytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        h.tool("artifact_upload_chunk", {"uploadRef": started["uploadRef"], "offset": 0, "data": base64.b64encode(data).decode("ascii")})
        return h.tool("artifact_upload_commit", {"uploadRef": started["uploadRef"]})["artifactRef"]
    return h.stage("upload " + path.name, run)


def handle(drive_object):
    key = "driveObjectIndex" if "driveObjectIndex" in drive_object else "driveObjectNumber"
    return {key: drive_object[key]}


def add_drives(h):
    """The newest installed G120C PN with a /<firmware> type identifier, added once per name without compile or save."""
    entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
    rows = sorted((e for e in entries if " PN" in (e.get("typeName") or "") and "/" in e["typeIdentifier"]),
                  key=lambda e: [int(x) for x in e["typeIdentifier"].rsplit("/", 1)[1].split(".") if x.isdigit()])
    require(rows, "No SINAMICS G120C PN with a /<firmware> type identifier in the installed catalog")
    h.report["drive"] = {k: rows[-1].get(k) for k in ("typeIdentifier", "articleNumber", "typeName", "version")}
    for name in DRIVES:
        prepared = h.prepare("hardware_add", {"typeIdentifier": rows[-1]["typeIdentifier"], "deviceName": name, "itemName": name + "Item"})
        applied = h.stage("apply hardware_add %s without compile or save" % name,
                          lambda: h.tool("change_apply", {**h.apply_args(prepared), "compile": False, "save": False}))
        require(applied["state"] == "applied", "The drive %s was not added" % name)


def drives(h, **arguments):
    """drive_observe of every drive (all drive pages), keyed by device name; without parameterNumbers only p1001 is read."""
    found, offset = {}, 0
    arguments = {"parameterNumbers": [1001], "includeComponents": False, "includeReadParameters": False, **arguments}
    while offset is not None:
        result = h.tool("drive_observe", {"maxItems": 2000, "driveOffset": offset, **arguments})
        for drive in result["drives"]:
            for name in DRIVES:
                if drive["devicePath"].endswith("/devices/" + name):
                    found[name] = drive
        offset = (result.get("discovery") or {}).get("nextDriveOffset")
    return found


def references(h):
    observed = h.stage("drive_observe after compile and save", lambda: drives(h))
    require(set(observed) == set(DRIVES) and all(observed[n]["driveObjects"] for n in DRIVES), "Expected both drives with drive objects: %s" % sorted(observed))
    refs = {n: {"hardwarePath": observed[n]["hardwarePath"], **handle(observed[n]["driveObjects"][0])} for n in DRIVES}
    h.report["driveObjects"] = refs
    return refs


def receipt(applied):
    """The device compile listed only the drives under notCompiled and compiled the PLC station cleanly."""
    skipped = applied["compile"].get("notCompiled") or []
    require(skipped and all(row["target"] in DRIVES for row in skipped), "Expected only the drives under notCompiled: %s" % skipped)
    require_clean_compile(applied["compile"], not_compiled=[row["targetPath"] for row in skipped])
    return {"targets": [t["targetPath"] for t in applied["compile"]["targets"]], "notCompiled": skipped}


def numeric_equal(text, value, type_name):
    if type_name in ("System.Single", "System.Double"):
        return text is not None and float(text) == float(value)
    return text == str(value)


def read_back(h, ref, rows, types):
    """drive_observe reads each written row back on its drive object."""
    numbers = sorted({int(r["name"][1:].split("[")[0].split(".")[0]) for r in rows})
    drive = drives(h, hardwarePath=ref["hardwarePath"], parameterNumbers=numbers)
    objects = [o for d in drive.values() if d["hardwarePath"] == ref["hardwarePath"] for o in d["driveObjects"]
               if handle(o) == {k: v for k, v in ref.items() if k != "hardwarePath"}]
    require(len(objects) == 1, "The drive object at %s is not listed once" % ref["hardwarePath"])
    values = {p["name"]: p["value"] for p in objects[0]["snapshot"]["parameters"]}
    result = {}
    for row in rows:
        observed = values.get(row["name"]) or {}
        require(numeric_equal(observed.get("text"), row["value"], types[row["name"]]), "%s reads %s, not %s" % (row["name"], observed, row["value"]))
        result[row["name"]] = observed
    return result


def summary(preview):
    """What the evidence keeps of a single-column preview: digests, rows, skips, target statuses and the hand-off."""
    target = preview.get("target")
    return {"source": preview["source"], "format": preview["format"], "encoding": preview["encoding"], "separator": preview["separator"],
            "axes": preview["axes"], "selectedAxis": preview["selectedAxis"], "metadata": preview["metadata"], "digest": preview["digest"],
            "summary": preview["summary"], "rows": [{k: r[k] for k in ("name", "value", "rawValue", "sourceRow", "unit")} for r in preview["rows"]],
            "skipped": [{k: s[k] for k in ("row", "category", "name")} for s in preview["skipped"]], "nextOffset": preview["nextOffset"],
            "warnings": preview["warnings"], "targetChecked": preview["targetChecked"],
            "target": None if target is None else {"statusCounts": target["statusCounts"], "identity": target["identity"], "warnings": target["warnings"],
                                                   "rows": [{k: r.get(k) for k in ("name", "status", "type", "current", "converted", "reason")} for r in target["rows"]]},
            "handoff": preview.get("handoff")}


def batch_summary(preview):
    return {"source": preview["source"], "format": preview["format"], "encoding": preview["encoding"], "separator": preview["separator"], "axes": preview["axes"],
            "digest": preview["digest"], "warnings": preview["warnings"], "handoff": preview["handoff"],
            "targets": [{"index": t["index"], "selection": t["selection"], "driveObject": t["driveObject"], "selectedAxis": t["selectedAxis"], "digest": t["digest"],
                         "summary": t["summary"], "rows": [{k: r[k] for k in ("name", "value", "rawValue", "sourceRow", "unit")} for r in t["rows"]],
                         "skipped": [{k: s[k] for k in ("row", "category", "name")} for s in t["skipped"]],
                         "target": None if t["target"] is None else {"statusCounts": t["target"]["statusCounts"], "warnings": t["target"]["warnings"],
                                                                     "rows": [{k: r.get(k) for k in ("name", "status", "type", "current", "converted", "reason")} for r in t["target"]["rows"]]}}
                        for t in preview["targets"]]}


def apply_handoff(h, label, handoff):
    """change_prepare with the hand-off's arguments unchanged, then apply with checkpoint, compile and save."""
    payload = handoff["changePrepare"]["payload"]
    rows = [r for item in payload.get("items", [payload]) for r in item["parameters"]]
    prepared = h.prepare("drive_parameter_set", payload)
    if "items" in payload:  # a batch preview lists one row per item under items, each with its own parameterChanges
        items = prepared["preview"]["items"]
        require([c["hardwarePath"] for c in items] == [i["hardwarePath"] for i in payload["items"]], "The batch preview lists other drive objects: %s" % items)
        changes = [c for item in items for c in item["parameterChanges"]]
    else:
        changes = prepared["preview"]["parameterChanges"]
    require([c["name"] for c in changes] == [r["name"] for r in rows], "change_prepare did not take the hand-off rows unchanged: %s" % prepared["preview"])
    applied = h.apply_prepared("drive_parameter_set", prepared)
    compiled = h.stage(label + ": the device compile lists only the drives as not compiled", lambda: receipt(applied))
    return prepared, {"changeId": prepared["changeId"], "parameterChanges": changes, "stages": applied["stages"], "readbacks": applied.get("readbacks"), "compile": compiled}


def single(h, label, ref, upload_ref, arguments):
    """Skeleton without a target, complete hand-off with one, applied unchanged, read back and previewed again."""
    skeleton = h.stage(label + ": preview without a target", lambda: h.tool(PREVIEW, {"uploadRef": upload_ref, "handoff": True, **arguments}))
    require(skeleton["targetChecked"] is False and skeleton["target"] is None and skeleton["handoff"]["complete"] is False and skeleton["nativeWrite"] is False,
            "A preview without a target claimed a check or a complete hand-off")
    targeted = h.stage(label + ": preview with the drive object as target", lambda: h.tool(PREVIEW, {"uploadRef": upload_ref, "handoff": True, **arguments, **ref}))
    handoff = targeted["handoff"]
    require(targeted["targetChecked"] is True and handoff["complete"] is True and targeted["digest"] == skeleton["digest"], "No complete hand-off: %s" % handoff)
    rows = handoff["changePrepare"]["payload"]["parameters"]
    statuses = {r["name"]: r for r in targeted["target"]["rows"]}
    _, applied = apply_handoff(h, label, handoff)
    readback = h.stage(label + ": drive_observe reads every written value back", lambda: read_back(h, ref, rows, {n: s["type"] for n, s in statuses.items()}))
    again = h.stage(label + ": a second preview reports the written rows unchanged", lambda: h.tool(PREVIEW, {"uploadRef": upload_ref, "handoff": True, **arguments, **ref}))
    require(all(statuses[r["name"]]["status"] == "ready" for r in rows) and all(r["status"] != "ready" for r in again["target"]["rows"])
            and again["handoff"]["complete"] is False, "The second preview still proposes writes: %s" % again["target"]["rows"])
    return {"skeleton": summary(skeleton), "targeted": summary(targeted), "applied": applied, "readback": readback, "afterwards": summary(again)}


def batch(h, label, upload_ref, targets, refs, fmt="auto"):
    """One batch preview over several drive objects; its items hand-off applied unchanged as one change, read back per drive."""
    arguments = {"uploadRef": upload_ref, "format": fmt, "handoff": True, "targets": targets}
    preview = h.stage(label + ": batch preview over %d drive objects" % len(targets), lambda: h.tool(PREVIEW, arguments))
    handoff = preview["handoff"]
    require(preview["mode"] == "batch" and all(t["targetChecked"] for t in preview["targets"] if t["rows"]) and handoff["complete"] is True,
            "The batch preview gave no complete hand-off: %s" % handoff)
    items = handoff["changePrepare"]["payload"]["items"]
    require(len(items) == len(handoff["itemTargets"]) and len({i["hardwarePath"] for i in items}) == len(items), "One item per drive object expected: %s" % items)
    guard = None
    if len(items) > 1:  # the existing guard still applies to an import batch: a protected number in the last item refuses the whole change
        forged = json.loads(json.dumps(handoff["changePrepare"]["payload"]))
        forged["items"][-1]["parameters"].append({"name": "p9301", "expected": forged["items"][-1]["parameters"][0]["expected"], "value": 1})

        def refused():
            error = h.call_error("change_prepare", {"kind": "drive_parameter_set", "payload": forged})
            require("items[%d]" % (len(items) - 1) in error.get("message", ""), "The refusal does not name the item: %s" % error)
            return error
        guard = h.stage(label + ": a Safety Integrated number added to the last item refuses the whole batch", refused)
    _, applied = apply_handoff(h, label, handoff)
    readback = {}
    for item, index in zip(items, handoff["itemTargets"]):
        target = preview["targets"][index]
        types = {r["name"]: r.get("type") for r in target["target"]["rows"]}
        ref = {"hardwarePath": item["hardwarePath"], **{k: item[k] for k in ("driveObjectIndex", "driveObjectNumber") if k in item}}
        name = next(n for n, r in refs.items() if r == ref)
        readback[name] = h.stage(label + ": drive_observe reads %s back" % name, lambda: read_back(h, ref, item["parameters"], types))
    again = h.stage(label + ": a second batch preview has nothing left to write", lambda: h.tool(PREVIEW, arguments))
    require(again["handoff"]["complete"] is False and all(r["status"] != "ready" for t in again["targets"] if t["target"] for r in t["target"]["rows"]),
            "The second batch preview still proposes writes: %s" % again["handoff"])
    return {"preview": batch_summary(preview), "guardRefusal": guard, "applied": applied, "readback": readback, "afterwards": batch_summary(again)}


def setup(h):
    h.owned_scratch("drive parameter import")
    h.watch_owned_tia()
    add_drives(h)
    h.apply("project_compile", {})
    return references(h)


def synthetic(h):
    refs = setup(h)
    h.report["sources"] = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size, "genuineExport": False}
                           for p in SYNTHETIC.values()]
    compare = upload(h, SYNTHETIC["compare"])
    error = h.stage("refuse the multi-column Compare Drives CSV without a selection", lambda: h.call_error(PREVIEW, {"uploadRef": compare}))
    require(error.get("code") == "DriveImportAxisAmbiguous", "Expected DriveImportAxisAmbiguous: %s" % error)
    h.report["ambiguous"] = error
    twice = h.stage("refuse a batch naming one drive object twice", lambda: h.call_error(PREVIEW, {"uploadRef": compare, "targets": [
        {"sourceDriveName": DRIVES[0], **refs[DRIVES[0]]}, {"sourceDriveName": DRIVES[1], **refs[DRIVES[0]]}]}))
    require(twice.get("code") == "InvalidRequest" and "same drive object" in twice.get("message", ""), "Expected the duplicate drive object refusal: %s" % twice)
    h.report["sameDriveObjectTwice"] = twice
    h.report["compareDrivesBatch"] = batch(h, "Compare Drives CSV", compare, [{"sourceDriveName": n, **refs[n]} for n in DRIVES], refs)
    h.report["userDefinedList"] = single(h, "user-defined list ZIP", refs[DRIVES[0]], upload(h, SYNTHETIC["udl"]), {"format": "userDefinedListJson"})
    h.report["starter"] = single(h, "STARTER CSV", refs[DRIVES[1]], upload(h, SYNTHETIC["starter"]), {"format": "starterCsv"})
    project = h.tool("tia_session_status")["projects"][0]["path"]
    h.report["fixtureProject"] = project
    if h.args.export_instructions:
        h.stage("write the genuine export instructions", lambda: write_instructions(h.args.export_instructions, project, refs))


def write_instructions(path, project, refs):
    exports = path.parent / "exports"
    exports.mkdir(parents=True, exist_ok=True)
    text = f"""Genuine TIA Portal exports for issue #359 (drive_parameter_import_preview)
=======================================================================

This fixture was created and saved by scripts/qualify_drive_parameter_import.py in an owned
scratch project. It holds a CPU 1511-1 PN and two SINAMICS G120C PN drives with different
parameter values. Please save two exports from it with the TIA Portal editor.

Project to open (TIA Portal V21, Project > Open):
  {project}

Drives in it (device names): {DRIVES[0]} and {DRIVES[1]}
  {DRIVES[0]}: p1001[0]=123.5, p1002[0]=-234.25, p1120[0]=12.5, p1121[0]=7.75, p1003[0]=345.5
  {DRIVES[1]}: p1001[0]=50, p1120[0]=7.5, p1121[0]=6.25, p1003[0]=100, p1004[0]=-12.5

Before exporting, set the TIA Portal user interface language to English
(Options > Settings > General > User interface language), because the Compare Drives
column names the importer accepts are the English ones (Number, Parameter text, Value (...)).

Save both files into:
  {exports}

1. compare-drives.csv
   Compare the two drives offline/offline with the Startdrive drive comparison
   ("Compare drives" / parameter comparison of {DRIVES[0]} against {DRIVES[1]}).
   If the editor offers a filter for differences only, use it (a short file is enough).
   Save the comparison as CSV under exactly this name: compare-drives.csv

2. UserDefinedList.json (or UserDefinedList.zip)
   Open the parameter view of {DRIVES[0]}, create a user-defined parameter list with
   p1001[0], p1002[0], p1120[0], p1121[0] and p1003[0], and export it.
   Keep the file name the editor proposes if it is UserDefinedList.json or a ZIP holding it;
   otherwise rename it to UserDefinedList.json (or UserDefinedList.zip).

Optional: the same Compare Drives export with the German user interface, saved as
compare-drives.de.csv, shows whether German column names must be supported too.

Then close the project without changing anything else, close TIA Portal and tell the agent.
It runs:
  python -B scripts\\qualify_drive_parameter_import.py --host <Host.exe> --worker <V21 worker.exe>
      --artifacts C:\\lq\\359 --run-native --genuine-exports {exports}

Drive object handles seen when the fixture was made: {json.dumps(refs)}
"""
    path.write_text(text, encoding="utf-8", newline="\r\n")
    return {"path": str(path), "exportsDirectory": str(exports), "project": project}


def genuine_files(directory):
    compare = directory / "compare-drives.csv"
    udl = next((directory / n for n in ("UserDefinedList.json", "UserDefinedList.zip") if (directory / n).is_file()), None)
    require(compare.is_file() and udl is not None, "Expected compare-drives.csv and UserDefinedList.json or .zip in %s" % directory)
    german = directory / "compare-drives.de.csv"
    return compare, udl, german if german.is_file() else None


def columns(h, upload_ref):
    """The value columns of a Compare Drives CSV that name one of the drives (sourceDriveName), tried name by name."""
    found = {}
    for name in DRIVES:
        result = h.client.request("tools/call", {"name": PREVIEW, "arguments": {"uploadRef": upload_ref, "format": "compareDrivesCsv", "sourceDriveName": name, "maxItems": 1}})
        content = result.get("structuredContent") or {}
        found[name] = (content.get("error") or {"code": "DriveImportAxisNotFound"}) if result.get("isError") else content["selectedAxis"]
    return found


def paged(h, label, upload_ref, column, ref, fmt):
    """A column too large for one batch: one complete hand-off per page of at most 200 rows, each applied unchanged."""
    results, offset = [], 0
    while offset is not None:
        page = h.stage("%s: page at offset %d" % (label, offset), lambda: h.tool(PREVIEW, {"uploadRef": upload_ref, "format": fmt, "sourceDriveName": column,
                                                                                            "handoff": True, "offset": offset, "maxItems": 200, **ref}))
        entry = {"offset": offset, "preview": summary(page)}
        if page["handoff"]["complete"]:
            rows = page["handoff"]["changePrepare"]["payload"]["parameters"]
            types = {r["name"]: r.get("type") for r in page["target"]["rows"]}
            _, entry["applied"] = apply_handoff(h, label, page["handoff"])
            entry["readback"] = h.stage("%s: page %d read back" % (label, offset), lambda: read_back(h, ref, rows, types))
        results.append(entry)
        offset = page["nextOffset"]
    return results


def genuine(h):
    compare_path, udl_path, german_path = genuine_files(h.args.genuine_exports)
    refs = setup(h)
    h.report["sources"] = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size, "genuineExport": True}
                           for p in (compare_path, udl_path, german_path) if p is not None]
    compare = upload(h, compare_path)
    matched = h.stage("match the Compare Drives value columns to the drives", lambda: columns(h, compare))
    h.report["compareColumns"] = matched
    names = [n for n in DRIVES if "name" in matched[n]]
    if not names:  # a single unnamed column, or names that differ from the device names: record what the file offers
        probe = h.stage("Compare Drives CSV without a selection", lambda: h.client.request("tools/call", {"name": PREVIEW, "arguments": {"uploadRef": compare, "maxItems": 5}}))
        content = probe.get("structuredContent") or {}
        h.report["compareProbe"] = content
        require(not probe.get("isError"), "No value column of compare-drives.csv names %s: %s" % (", ".join(DRIVES), content.get("error")))
        names = [None]
    targets = [{**({"sourceDriveName": n} if n else {}), **refs[n or DRIVES[0]]} for n in names]
    result = h.client.request("tools/call", {"name": PREVIEW, "arguments": {"uploadRef": compare, "handoff": True, "targets": targets}})
    error = (result.get("structuredContent") or {}).get("error") or {}
    if result.get("isError") and error.get("code") == "InvalidRequest" and ("offset paging" in error.get("message", "") or "page by page" in error.get("message", "")):
        h.report["compareBatchRefused"] = error
        h.report["compareDrives"] = {n or DRIVES[0]: paged(h, "Compare Drives CSV %s" % (n or DRIVES[0]), compare, n, refs[n or DRIVES[0]], "compareDrivesCsv") for n in names}
    else:
        require(not result.get("isError"), "The batch preview failed: %s" % error)
        h.report["compareDrives"] = batch(h, "Compare Drives CSV", compare, targets, refs)
    udl = upload(h, udl_path)
    skeleton = h.stage("user-defined list: drive objects of the file", lambda: h.client.request("tools/call", {"name": PREVIEW, "arguments": {"uploadRef": udl, "format": "userDefinedListJson", "maxItems": 1}}))
    content = skeleton.get("structuredContent") or {}
    h.report["userDefinedListProbe"] = content.get("error") or {"axes": content.get("axes"), "metadata": content.get("metadata"), "summary": content.get("summary")}
    axes = content.get("axes") or []
    selection = {}
    if skeleton.get("isError"):
        require((content.get("error") or {}).get("code") == "DriveImportAxisAmbiguous", "The user-defined list failed: %s" % content.get("error"))
        selection = {"sourceDriveName": DRIVES[0]}
    name = next((a["name"] for a in axes if a["name"] in DRIVES), DRIVES[0])
    h.report["userDefinedList"] = single(h, "user-defined list", refs[name], udl, {"format": "userDefinedListJson", **selection})
    if german_path is not None:
        german = upload(h, german_path)
        outcome = h.client.request("tools/call", {"name": PREVIEW, "arguments": {"uploadRef": german, "maxItems": 5}})
        h.report["germanCompare"] = (outcome.get("structuredContent") or {}).get("error") or summary(outcome["structuredContent"])


def body(h):
    (genuine if h.args.genuine_exports else synthetic)(h)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--genuine-exports", type=Path, help="Directory with compare-drives.csv and UserDefinedList.json or .zip saved in the TIA editor.")
    parser.add_argument("--export-instructions", type=Path, help="Keep the synthetic run's saved scratch as the export fixture and write instructions to this file.")
    args = parser.parse_args()
    require(not (args.genuine_exports and args.export_instructions), "--genuine-exports and --export-instructions exclude each other")
    args.runner = __file__
    args.host_args = ("--toolsets", "core,reviews")
    inputs = list(genuine_files(args.genuine_exports)) if args.genuine_exports else list(SYNTHETIC.values())
    limitations = LIMITATIONS + ([] if args.genuine_exports else [SYNTHETIC_LIMITATION])
    profile = ("#359 genuine TIA exports" if args.genuine_exports else "#359 synthetic exports") + \
        " through drive_parameter_import_preview into drive_parameter_set on two SINAMICS G120C PN in one owned scratch CPU 1511-1 PN"
    Harness(args, "di_", profile, limitations, [p for p in inputs if p is not None]).run(body)
