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

--genuine-exports DIR reads the exports a person saved from that fixture with the TIA Portal V21 editor and applies them to a
fresh scratch project with the same two drive names. V21 saves the user-defined list and the parameter view as CSV:
- UserDefinedList.csv (English UI) is applied to TiaMcpDrive and param-view-compare.csv (English UI, compared with the
  factory setting) to TiaMcpDrive2, each restricted to the rows p1001[0], p1002[0], p1120[0], p1121[0] and p1003[0] of its
  complete hand-off, then read back; a second preview reports those rows unchanged;
- the optional UserDefinedList.de.csv, param-view-compare.de.csv (German UI, decimal comma) and param-view.csv (no
  compare) are previewed against the written drive and must report the same rows unchanged;
- an optional compare-drives.csv (a multi-drive Compare Drives CSV, which the V21 editor did not offer offline) is matched
  to the drives by column name and applied; a column too large for one batch is handed off page by page.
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
GENUINE_LIMITATION = ("The genuine exports were saved by a person with the TIA Portal V21 editor from the owned fixture project; they are applied "
                      "to a fresh scratch project. The V21 editor offered no offline multi-drive Compare Drives CSV, so that format is not part of this run "
                      "unless compare-drives.csv is present.")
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
    readback = h.stage(label + ": drive_observe reads every written value back", lambda: read_back(h, ref, rows, {n: s.get("type") for n, s in statuses.items()}))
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

Save the files into:
  {exports}

1. UserDefinedList.csv
   Open the parameter view of {DRIVES[0]}, create a user-defined parameter list with
   p1001[0], p1002[0], p1120[0], p1121[0] and p1003[0] and save it "with values".
   TIA Portal V21 saves it as CSV only; keep the name UserDefinedList.csv.

2. param-view-compare.csv
   In the parameter view of {DRIVES[0]}, compare with the factory setting (the only
   offline comparison V21 offers there) and save the view as param-view-compare.csv.

Optional, with the German user interface (Options > Settings > General > User interface
language): the same two files as UserDefinedList.de.csv and param-view-compare.de.csv;
and the parameter view without comparison as param-view.csv.
A multi-drive Compare Drives CSV (compare-drives.csv) is used if present.

Then close the project without changing anything else, close TIA Portal and tell the agent.
It runs:
  python -B scripts\\qualify_drive_parameter_import.py --host <Host.exe> --worker <V21 worker.exe>
      --artifacts C:\\lq\\359 --run-native --genuine-exports {exports}

Drive object handles seen when the fixture was made: {json.dumps(refs)}
"""
    path.write_text(text, encoding="utf-8", newline="\r\n")
    return {"path": str(path), "exportsDirectory": str(exports), "project": project}


GENUINE = {"udl": "UserDefinedList.csv", "view": "param-view-compare.csv", "udlDe": "UserDefinedList.de.csv",
           "viewDe": "param-view-compare.de.csv", "viewPlain": "param-view.csv", "compare": "compare-drives.csv"}
GENUINE_ROWS = ("p1001[0]", "p1002[0]", "p1120[0]", "p1121[0]", "p1003[0]")


def genuine_files(directory):
    """The V21 exports in the directory: UserDefinedList.csv and param-view-compare.csv are required, the others optional."""
    found = {key: directory / name for key, name in GENUINE.items() if (directory / name).is_file()}
    require("udl" in found and "view" in found, "Expected %s and %s in %s" % (GENUINE["udl"], GENUINE["view"], directory))
    return found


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


def pages(h, label, arguments):
    """Every page of a preview with handoff (at most 200 rows each, drive_parameter_set's limit), following nextOffset."""
    result, offset = [], 0
    while offset is not None:
        page = h.stage("%s (offset %d)" % (label, offset), lambda: h.tool(PREVIEW, {**arguments, "offset": offset}))
        result.append(page)
        offset = page["nextOffset"]
    return result


def target_rows(page):
    """The pre-checked rows of a page; a page that only lists skipped rows (rows and skips page together) checks no target."""
    return (page.get("target") or {}).get("rows") or []


def selected_rows(h, label, ref, upload_ref, fmt, names):
    """Skeleton and targeted preview (auto-detected format, every page), then the complete hand-off rows of the named
    parameters, applied unchanged as one drive_parameter_set, read back, and a second preview reporting them unchanged."""
    arguments = {"uploadRef": upload_ref, "handoff": True, "maxItems": 200}
    skeleton = pages(h, label + ": preview without a target", arguments)
    require(all(s["format"] == fmt and s["targetChecked"] is False and s["handoff"]["complete"] is False for s in skeleton),
            "Expected %s and a skeleton hand-off: %s" % (fmt, [s["format"] for s in skeleton]))
    targeted = pages(h, label + ": preview with the drive object as target", {**arguments, **ref})
    statuses = {r["name"]: r for page in targeted for r in target_rows(page)}
    require(all(page["targetChecked"] is (len(page["rows"]) > 0) and page["digest"] == skeleton[0]["digest"] for page in targeted)
            and all(statuses[n]["status"] == "ready" for n in names), "The rows %s are not all ready: %s" % (names, [statuses.get(n) for n in names]))
    ready = [r for page in targeted if page["handoff"]["complete"] for r in page["handoff"]["changePrepare"]["payload"]["parameters"]]
    chosen = [r for r in ready if r["name"] in names]
    require(sorted(r["name"] for r in chosen) == sorted(names), "The hand-off does not carry %s" % (names,))
    handoff = json.loads(json.dumps(next(page["handoff"] for page in targeted if any(r["name"] in names for r in page["handoff"]["changePrepare"]["payload"]["parameters"]))))
    handoff["changePrepare"]["payload"]["parameters"] = chosen  # the hand-off rows themselves, unchanged; only other ready rows are left out
    _, applied = apply_handoff(h, label, handoff)
    readback = h.stage(label + ": drive_observe reads every written value back", lambda: read_back(h, ref, chosen, {n: s.get("type") for n, s in statuses.items()}))
    again = pages(h, label + ": a second preview reports the written rows unchanged", {**arguments, **ref})
    after = {r["name"]: r["status"] for page in again for r in target_rows(page)}
    require(all(after[n] == "unchanged" for n in names), "The second preview does not report %s unchanged: %s" % (names, {n: after.get(n) for n in names}))
    return {"skeleton": [summary(s) for s in skeleton], "targeted": [summary(s) for s in targeted], "applied": applied, "readback": readback,
            "afterwards": [summary(s) for s in again], "otherReadyRows": [r["name"] for r in ready if r["name"] not in names]}


def unchanged(h, label, ref, upload_ref, fmt, names, locale):
    """A variant of a written file (another UI language or no compare) previewed against the written drive: the same rows are unchanged."""
    previews = pages(h, label, {"uploadRef": upload_ref, "handoff": True, "maxItems": 200, **ref})
    after = {r["name"]: r["status"] for page in previews for r in target_rows(page)}
    require(all(p["format"] == fmt and p["metadata"]["locale"] == locale for p in previews) and all(after.get(n) == "unchanged" for n in names),
            "%s: expected %s (%s) with %s unchanged: %s %s" % (label, fmt, locale, names, previews[0]["format"], {n: after.get(n) for n in names}))
    return [summary(p) for p in previews]


def genuine(h):
    files = genuine_files(h.args.genuine_exports)
    refs = setup(h)
    h.report["sources"] = [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "bytes": p.stat().st_size, "genuineExport": True,
                            "editor": "TIA Portal V21"} for p in files.values()]
    h.report["userDefinedList"] = selected_rows(h, "V21 user-defined list CSV (English UI) on " + DRIVES[0], refs[DRIVES[0]], upload(h, files["udl"]),
                                                "userDefinedListCsv", GENUINE_ROWS)
    h.report["parameterView"] = selected_rows(h, "V21 parameter view CSV compared (English UI) on " + DRIVES[1], refs[DRIVES[1]], upload(h, files["view"]),
                                              "parameterViewCsv", GENUINE_ROWS)
    variants = {}
    for key, fmt, drive, locale in (("udlDe", "userDefinedListCsv", DRIVES[0], "de"), ("viewDe", "parameterViewCsv", DRIVES[1], "de"),
                                    ("viewPlain", "parameterViewCsv", DRIVES[1], "en")):
        if key in files:
            variants[files[key].name] = unchanged(h, "%s against %s: the written rows are unchanged" % (files[key].name, drive), refs[drive],
                                                  upload(h, files[key]), fmt, GENUINE_ROWS, locale)
    h.report["variants"] = variants
    if "compare" in files:
        compare_drives(h, files["compare"], refs)


def compare_drives(h, compare_path, refs):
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


def body(h):
    (genuine if h.args.genuine_exports else synthetic)(h)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--genuine-exports", type=Path, help="Directory with UserDefinedList.csv and param-view-compare.csv (optional: the .de.csv variants, "
                        "param-view.csv, compare-drives.csv) saved with the TIA Portal V21 editor.")
    parser.add_argument("--export-instructions", type=Path, help="Keep the synthetic run's saved scratch as the export fixture and write instructions to this file.")
    args = parser.parse_args()
    require(not (args.genuine_exports and args.export_instructions), "--genuine-exports and --export-instructions exclude each other")
    args.runner = __file__
    args.host_args = ("--toolsets", "core,reviews")
    inputs = list(genuine_files(args.genuine_exports).values()) if args.genuine_exports else list(SYNTHETIC.values())
    limitations = LIMITATIONS + ([GENUINE_LIMITATION] if args.genuine_exports else [SYNTHETIC_LIMITATION])
    profile = ("#359 genuine TIA exports" if args.genuine_exports else "#359 synthetic exports") + \
        " through drive_parameter_import_preview into drive_parameter_set on two SINAMICS G120C PN in one owned scratch CPU 1511-1 PN"
    Harness(args, "di_", profile, limitations, inputs).run(body)
