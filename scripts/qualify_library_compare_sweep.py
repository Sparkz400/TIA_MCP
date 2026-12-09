"""Qualify library_compare_sweep (#365) natively on owned fixtures: one reference global library swept across unopened
projects and libraries, compared row for row with single library_compare calls, with per-input failures and read-only proof."""
from __future__ import annotations

import argparse
import hashlib
import os
from pathlib import Path
import shutil

from library_native_harness import Harness, identity, require

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "fixtures/libraries/sweep"
INNER, OUTER, EXTRA, LOCAL = "TiaMcpSweepInner", "TiaMcpSweepOuter", "TiaMcpSweepExtra", "TiaMcpSweepLocal"


def key(path):
    return os.path.normcase(os.path.abspath(path))


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def folder_hash(path):
    """Content hash of every file below a folder (relative path, size, bytes): the saved state the sweep must not change."""
    digest = hashlib.sha256()
    folder = Path(path)
    for file in sorted(p for p in folder.rglob("*") if p.is_file()):
        digest.update(("%s\n%d\n" % (file.relative_to(folder).as_posix(), file.stat().st_size)).encode())
        digest.update(file.read_bytes())
    return digest.hexdigest()


def native_rows(rows):
    return [{k: row.get(k) for k in ("left", "right", "status", "depth")} for row in rows]


def library_path(h, identifier):
    return next(x for x in h.tool("library_list")["libraries"] if x["libraryId"] == identifier)["path"]


def body(h):
    documents = h.directory / "documents"
    documents.mkdir()
    for path in FIXTURES.glob("*.udt"):
        shutil.copy2(path, documents)
    facts = h.report["fixtureFacts"] = {}

    # --- Session 1, authoring project A: Inner, Outer (requires Inner) and Extra 1.0.0. Reference generation one (R1):
    # Outer and Extra (carrying Inner 1.0.0) and a block master copy, saved and archived.
    plc = h.owned_scratch("authoring")
    library = h.project_library()
    released = {name: h.release(library, h.create_type(library, documents, name, "types", plc), "1.0.0") for name in (INNER, OUTER, EXTRA)}
    r1 = h.apply("library_create", {"schemaVersion": 1, "name": "SweepReference"})["journal"]["result"]["library"]["libraryId"]
    h.apply("library_publish", h.selected(library, [released[OUTER], released[EXTRA]], destinationLibraryId=r1))
    blocks = sorted(h.tool("project_inventory", {"maxItems": 1000})["blocks"], key=lambda b: (b.get("name") == "Main", b["path"]))
    require(blocks, "The scratch PLC has no block for a master copy")
    h.apply("library_create_master_copy", {"schemaVersion": 1, "destinationLibraryId": r1, "target": {"plcPath": plc},
                                           "object": {"kind": "block", "objectPath": blocks[0]["path"]}})
    generation_one = h.archive(r1)
    r1_path = library_path(h, r1)
    authoring_path = h.tool("tia_session_status")["projects"][0]["path"]
    facts.update(masterCopySource=blocks[0]["path"], generationOneLibrary=r1_path, generationOneArchive=generation_one,
                 authoringProject=authoring_path, versions={k: identity(v) for k, v in released.items()})
    h.tool("library_close", {"libraryId": r1})
    h.stage("close authoring session", lambda: h.tool("tia_detach"))

    # --- Session 2, editor project E: Inner alone from generation one, edited to 1.1.0 (no dependent type in this PLC),
    # released and made default; published into a writable working copy of R1, which becomes the reference R2.
    editor_plc = h.owned_scratch("editor")
    source = h.open_archive(generation_one)
    h.apply("library_instantiate", h.selected(source, [released[INNER]], target={"plcPath": editor_plc}))
    h.tool("library_close", {"libraryId": source})
    editor_library = h.project_library()
    inner_one = next(v for v in h.versions(editor_library, INNER) if v["versionGuid"] == released[INNER]["versionGuid"])
    in_work = h.edit_source(editor_library, editor_plc, inner_one, INNER, (FIXTURES / "changes" / (INNER + ".udt")).read_text(encoding="utf-8"),
                            composition="types", extension=".udt")
    inner_two = h.release(editor_library, in_work, "1.1.0")
    h.apply("library_set_default", h.selected(editor_library, [inner_two]))
    r2 = h.stage("open a writable working copy of R1", lambda: h.tool("library_open", {"request": {
        "path": r1_path, "expectedSha256": sha(r1_path), "writableWorkingCopy": True}}))["libraryId"]
    h.apply("library_publish", h.selected(editor_library, [inner_two], destinationLibraryId=r2))
    h.apply("library_set_default", h.selected(r2, [inner_two]))
    reference_path = library_path(h, r2)
    editor_path = h.tool("tia_session_status")["projects"][0]["path"]
    facts.update(referenceLibrary=reference_path, editorProject=editor_path, innerTwo=identity(inner_two))
    h.tool("library_close", {"libraryId": r2})
    h.stage("close editor session", lambda: h.tool("tia_detach"))

    # --- Session 3, consumer project B: Outer 1.0.0 from generation one (Inner 1.0.0 comes with it) and a local type.
    consumer_plc = h.owned_scratch("consumer")
    source = h.open_archive(generation_one)
    h.apply("library_instantiate", h.selected(source, [released[OUTER]], target={"plcPath": consumer_plc}))
    h.tool("library_close", {"libraryId": source})
    consumer_library = h.project_library()
    h.release(consumer_library, h.create_type(consumer_library, documents, LOCAL, "types", consumer_plc), "1.0.0")
    consumer_path = h.tool("tia_session_status")["projects"][0]["path"]
    facts["consumerProject"] = consumer_path
    h.stage("close consumer session", lambda: h.tool("tia_detach"))

    # Inputs that must fail per input: a corrupt project, an older project, a local session file, a missing path.
    inputs_folder = h.directory / "inputs"
    (inputs_folder / "Broken").mkdir(parents=True)
    broken = inputs_folder / "Broken" / "Broken.ap21"
    broken.write_bytes(b"not a TIA project\n" * 64)
    (inputs_folder / "Old.ap20").write_bytes(b"older\n")
    (inputs_folder / "Session.als21").write_bytes(b"session\n")
    missing = str(inputs_folder / "Missing.ap21")

    # --- Session 4: the sweep, in an empty owned Portal.
    h.owned_portal("sweep")
    ref = h.stage("open the reference read-only", lambda: h.tool("library_open", {"request": {"path": reference_path, "expectedSha256": sha(reference_path)}}))["libraryId"]
    hashed = {"authoring": Path(authoring_path).parent, "editor": Path(editor_path).parent, "consumer": Path(consumer_path).parent, "generationOneLibrary": Path(r1_path).parent,
              "reference": Path(reference_path).parent, "inputsFolder": inputs_folder}
    before = {name: folder_hash(path) for name, path in hashed.items()}
    before["generationOneArchive"] = sha(generation_one["path"])

    names = {key(authoring_path): "A", key(editor_path): "E", key(consumer_path): "B", key(r1_path): "R1", key(reference_path): "R2",
             key(generation_one["path"]): "G1", key(missing): "missing", key(broken): "broken", key(inputs_folder / "Old.ap20"): "old",
             key(inputs_folder / "Session.als21"): "session"}
    explicit = [authoring_path, editor_path, consumer_path, r1_path, reference_path, generation_one["path"], missing]
    sweep = h.stage("library_compare_sweep", lambda: h.tool("library_compare_sweep", {"request": {
        "referenceLibraryId": ref, "inputs": explicit, "folder": str(inputs_folder), "report": "csv"}}))
    rows = {names.get(key(x["path"]), x["path"]): x for x in sweep["inputs"]}
    index = {name: row["index"] for name, row in rows.items()}
    h.report["sweepSummary"] = {name: {k: row.get(k) for k in ("index", "status", "kind", "alreadyOpen", "opened", "openedFrom", "copiedFiles", "closed", "readOnly", "workingCopyDeleted", "summary", "counts",
                                                              "error", "sourceState", "truncated", "elapsedSeconds")} for name, row in rows.items()}
    h.report["sweepAggregate"] = {k: sweep.get(k) for k in ("reportId", "complete", "incompleteReasons", "aggregate", "readOnly", "resolution", "elapsedSeconds", "artifacts")}

    def outcomes():
        observed = {name: row["status"] for name, row in rows.items()}
        expected = {"A": "compared", "E": "compared", "B": "compared", "R1": "compared", "R2": "compared", "G1": "compared",
                    "missing": "failed", "broken": "failed", "old": "failed", "session": "failed"}
        require(observed == expected, "Per-input outcomes differ: %s" % observed)
        codes = {name: row["error"]["code"] for name, row in rows.items() if row["status"] == "failed"}
        require(codes["missing"] == "InputNotFound" and codes["old"] == "UpgradeRequired" and codes["session"] == "UnsupportedInput", "Host-side refusals differ: %s" % codes)
        require(codes["broken"] in ("InputOpenFailed", "ProjectLocked"), "A corrupt project must fail per input: %s" % rows["broken"]["error"])
        aggregate = sweep["aggregate"]
        require(aggregate["compared"] == 6 and aggregate["failed"] == 4 and aggregate["notRun"] == 0 and aggregate["outcomeUnknown"] == 0, "Aggregate differs: %s" % aggregate)
        require({names.get(key(x["path"])) for x in aggregate["failedInputs"]} == set(codes), "The aggregate does not name every failed input")
        for name in ("A", "E", "B", "R1", "R2", "G1"):
            row = rows[name]
            require(row["opened"] is True and row["closed"] is True and row["alreadyOpen"] is False and row["readOnly"] is True and row["workingCopyDeleted"] is True
                    and row["openedFrom"] in ("ownedWorkingCopy", "ownedArchiveRetrieval"), name + " was not compared from an owned copy that was closed and deleted")
        require(not sweep["readOnly"]["inputsLeftOpen"] and not sweep["readOnly"]["sourcesChanged"], "An input was left open or its source changed")
        require(sweep["complete"] is True, "A run with only per-input failures is complete: %s" % sweep["incompleteReasons"])
        return {"codes": codes, "nativeMessages": {n: rows[n]["error"].get("details", {}).get("nativeMessage") for n in codes}}
    h.stage("per-input outcomes and failures", outcomes)

    def page(section, index_, report=None):
        result, offset = [], 0
        while offset is not None:
            chunk = h.tool("library_compare_sweep", {"request": {"reportId": report or sweep["reportId"], "section": section, "inputIndex": index_, "rowOffset": offset, "maxRows": 7}})
            result.extend(chunk["rows"])
            offset = chunk["nextRowOffset"]
        return result

    def type_status(name):
        return {row["typeName"]: row["versionStatus"] for row in page("typeRows", index[name])}

    def outdated(name):
        findings = page("dependencyFindings", index[name])
        found = [f for f in findings if f["typeName"] == OUTER and f["dependency"] == INNER]
        require(len(found) == 1 and found[0]["status"] == "outdated" and found[0]["requiredVersion"] == "1.0.0" and found[0]["referenceDefault"] == "1.1.0",
                "%s: outdated dependency finding differs: %s" % (name, findings))
        return found[0]

    def masters(name):
        return [{k: row.get(k) for k in ("name", "status", "referenceContents", "inputContents")} for row in page("masterCopyRows", index[name])]

    def type_rows():
        observed = {name: type_status(name) for name in ("A", "E", "B", "R1", "R2", "G1")}
        expected = {
            "A": {INNER: "referenceNewer", OUTER: "equal", EXTRA: "equal"},
            "E": {INNER: "equal", OUTER: "missingInInput", EXTRA: "missingInInput"},
            "B": {INNER: "referenceNewer", OUTER: "equal", EXTRA: "missingInInput", LOCAL: "missingInReference"},
            "R1": {INNER: "referenceNewer", OUTER: "equal", EXTRA: "equal"},
            "R2": {INNER: "equal", OUTER: "equal", EXTRA: "equal"},
            "G1": {INNER: "referenceNewer", OUTER: "equal", EXTRA: "equal"},
        }
        require(observed == expected, "Type rows differ: %s" % observed)
        return observed
    h.stage("type rows: matching, older, missing and local-only types", type_rows)

    def dependency_rows():
        found = {name: outdated(name) for name in ("A", "B", "R1", "G1")}
        require(found["B"]["inputDefault"] == "1.0.0" and found["B"]["inputStatus"] == "current" and found["B"]["referenceStatus"] == "outdated", "Consumer finding sides differ")
        require(not [f for f in page("dependencyFindings", index["E"]) if f["status"] == "outdated"], "The editor has no dependent type, so no outdated finding")
        return found
    h.stage("outdated-dependency findings per type version", dependency_rows)

    def master_rows():
        observed = {name: masters(name) for name in ("A", "B", "R1", "R2", "G1")}
        for name in ("A", "B"):
            require(len(observed[name]) == 1 and observed[name][0]["status"] == "missingInInput" and observed[name][0]["referenceContents"], name + ": master copy row differs")
        for name in ("R1", "R2", "G1"):
            require(len(observed[name]) == 1 and observed[name][0]["status"] == "descriptionsEqual", name + ": master copy row differs")
        return observed
    h.stage("master-copy content descriptions", master_rows)

    def artifacts():
        for kind in ("json", "csv"):
            artifact = sweep["artifacts"][kind]
            data = Path(artifact["path"]).read_bytes()
            require(sha(artifact["path"]) == artifact["sha256"] and len(data) == artifact["bytes"], kind + " report digest or size differs")
        csv = Path(sweep["artifacts"]["csv"]["path"]).read_text(encoding="utf-8-sig").splitlines()
        require(any(",dependency," in line and ",outdated," in line for line in csv[1:]), "CSV lacks the outdated dependency row")
        require(sum(",failure," in line for line in csv[1:]) == 4, "CSV failure rows differ")
        return {kind: sweep["artifacts"][kind] for kind in ("json", "csv")} | {"csvLines": len(csv)}
    h.stage("retained JSON and CSV report with digest and size", artifacts)

    def unchanged():
        after = {name: folder_hash(path) for name, path in hashed.items()}
        after["generationOneArchive"] = sha(generation_one["path"])
        require(after == before, "A swept source changed: before %s after %s" % (before, after))
        return {"contentHashes": after, "hostSourceState": {n: r["sourceState"]["unchanged"] for n, r in rows.items() if r.get("sourceState")}}
    h.stage("no swept source changed (content hashes)", unchanged)

    # --- Direct library_compare on the same pairs.
    def direct(name, right):
        result = h.tool("library_compare", {"request": {"leftLibraryId": ref, "rightLibraryId": right}})
        swept = page("compareRows", index[name])
        require(not result["truncated"] and native_rows(result["items"]) == native_rows(swept), "Sweep rows differ from library_compare for " + name)
        return {"rows": len(swept)}

    def direct_library(name, path):
        def check():
            opened = h.tool("library_open", {"request": {"path": path, "expectedSha256": sha(path)}})["libraryId"]
            try:
                return direct(name, opened)
            finally:
                h.tool("library_close", {"libraryId": opened})
        return check
    for name, path in (("G1", generation_one["path"]), ("R1", r1_path), ("R2", reference_path)):
        h.stage(name + " rows equal a direct library_compare", direct_library(name, path))

    # --- An input already open in the Portal: B opened as the primary project (after the content-hash check) is read in
    # place and left open; another project input then fails per input, since its working copy cannot be opened primary.
    h.stage("open B", lambda: h.tool("project_open", {"path": consumer_path}))
    second = h.stage("library_compare_sweep with B open", lambda: h.tool("library_compare_sweep", {"request": {
        "referenceLibraryId": ref, "inputs": [consumer_path, authoring_path, r1_path]}}))
    h.report["openInputSweep"] = {k: second.get(k) for k in ("reportId", "complete", "aggregate", "readOnly", "artifacts")} | {
        "inputs": [{k: x.get(k) for k in ("index", "path", "status", "alreadyOpen", "opened", "closed", "readOnly", "error", "summary")} for x in second["inputs"]]}

    def already_open():
        b, a, r1_row = second["inputs"]
        require(b["status"] == "compared" and b["alreadyOpen"] is True and b["opened"] is False and b["closed"] is False, "The open project must be read in place and left open")
        require(a["status"] == "failed" and a["error"]["code"] == "PrimaryProjectOpen", "A project input with a primary project open must fail per input: %s" % a)
        require(r1_row["status"] == "compared", "A library input still compares with a project open")
        require(not second["readOnly"]["inputsLeftOpen"], "The already-open project is not reported as left open by the sweep")
        in_place = page("compareRows", b["index"], second["reportId"])
        require(native_rows(in_place) == native_rows(page("compareRows", index["B"])), "B read in place differs from B read from its working copy")
        return {"rows": len(in_place)}
    h.stage("an already-open project is read in place; a second project input fails", already_open)
    h.stage("B rows equal a direct library_compare", lambda: direct("B", h.project_library()))
    h.stage("close sweep session", lambda: h.tool("tia_detach"))

    # A direct library_compare needs the project opened as primary (V21 refuses CompareToLibrary in a read-only project).
    for name, path in (("A", authoring_path), ("E", editor_path)):
        h.owned_portal("direct " + name)
        h.stage("open " + name, lambda path=path: h.tool("project_open", {"path": path}))
        ref = h.tool("library_open", {"request": {"path": reference_path, "expectedSha256": sha(reference_path)}})["libraryId"]
        h.stage(name + " rows equal a direct library_compare", lambda name=name: direct(name, h.project_library()))
        h.stage("close direct session " + name, lambda: h.tool("tia_detach"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    inputs = sorted(p for p in FIXTURES.rglob("*") if p.is_file())
    Harness(args, "sw_", "V21 library_compare_sweep: one reference global library across unopened projects and libraries", [
        "Owned scratch projects and libraries only; one PLC per project, PLC data types and one block master copy.",
        "No UMAC-protected or multiuser input, no project locked by another Portal, no V14..V20 input opened (the older and session files are refused before any native call).",
        "The time budget and a lost worker are covered by the offline tests only."], inputs).run(body)
