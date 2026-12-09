"""Qualify drive_safety_checksum_recalculate natively in one owned scratch CPU 1511-1 PN (#353).

The Host refuses the kind without --enable-safety-changes before any worker call (SafetyChangesDisabled); the runner
checks that first, then restarts the Host with the option. It adds one drive per family from the catalog entries of the
8 December 2026 activation probe (SINAMICS G220 V6.6, S210 V6.4, S200 V6.5, S220 V6.6, the S120 Integrated of a SIMATIC
Drive Controller V5.2.3 and a G120C PN 4.7.14) and compiles the project.

Per family: the preview (serviceAvailable, eligible, reason; it never calls UpdateCheckSums), and for each eligible drive
an apply with checkpoint, compile=false and save, recording Startdrive's native result per drive object and the change's
own parameter comparison. Independently of the change, drive_observe reads every p/r 9300..10999 parameter (Parameters
and ReadParameters) of every drive before and after each apply, so the record shows the checksum state before and after
and that no other drive changed. A failed apply (native false, exception, or a change outside the checksum state) must
end recovery_required and is restored from its checkpoint.

Also: G120C PN and S120 Integrated refused with UnsupportedCapability (no FunctionInUse, so not third-generation); an empty selection with and without emptyAcknowledged; a mixed batch;
duplicate and unknown handles; compile=true refused; a stale preview refused after a competing change.

Run B (--qualification-worker, a worker built with -p:DriveSafetyChecksumQualification=true, not shipped): a failure
injected after the checkpoint and before the first native call (TIAMCP_SAFETY_CHECKSUM_FAIL_BEFORE_CALL) must leave a
restorable change; and TIAMCP_SAFETY_CHECKSUM_FIXTURE writes p9604 (SI Freigabe) on the owned scratch to find out whether the public API
can enable Safety Integrated offline, then recalculates again.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import time
import uuid

from library_native_harness import Harness, require
from qualify_drives import handle, outcome

KIND = "drive_safety_checksum_recalculate"
SAFETY_NUMBERS = list(range(9300, 11000))
ENTRIES = {
    "G220": ("G220", "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220"),
    "S210": ("S210", "OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210"),
    "S200": ("S200", "OrderNumber:6SL5510-1BE17-0AFx/V6.5/S200"),
    "S220": ("S220", "OrderNumber:6SL5140-3MA00-0Axx/V6.6/S220"),
    "S120": ("S120", "OrderNumber:6ES7615-xDS1x-0xxx/V5.2.3/S120"),
    "G120C": ("G120C PN", "OrderNumber:6SL3210-1KE32-4UF1/4.7.14"),
}
LIMITATIONS = [
    "One drive per family from the catalog entries of the 8 December activation probe, one drive object each, none connected to the CPU.",
    "Recalculation only: no Safety Integrated configuration through the shipped worker, no F-parameter write, no safety program compile, "
    "no download and no acceptance test. A calculated checksum is not a validated safety function.",
    "The p9604 fixture and the injected interruption exist only in a DriveSafetyChecksumQualification=true worker build (run B).",
]


def selected(h):
    """The families this run adds (--families splits the qualification over shorter runs)."""
    return [f for f in ENTRIES if not h.args.families or f in h.args.families]


def add_drives(h):
    for family in selected(h):
        text, identifier = ENTRIES[family]
        found = [e for e in h.tool("hardware_catalog_search", {"filter": text, "maxItems": 400})["entries"] if e.get("typeIdentifier") == identifier]
        require(found, "The installed catalog lacks " + identifier)
        device = "Drv" + family
        h.apply_prepared("hardware_add", h.prepare("hardware_add", {"typeIdentifier": identifier, "deviceName": device, "itemName": device + "Item"}), deferred=True)
    h.apply("project_compile", {})
    error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1]})
    require(error is None, "drive_observe failed: %s" % error)
    refs = {}
    for family in selected(h):
        rows = [(d, o) for d in observed["drives"] if "/devices/Drv%s/" % family in d["hardwarePath"] + "/" for o in d["driveObjects"]]
        require(rows, "drive_observe lists no drive object of the %s" % family)
        drive, obj = rows[0]
        refs[family] = {"hardwarePath": drive["hardwarePath"], **handle(obj)}
    h.report["driveObjects"] = refs
    h.report["catalogEntries"] = {family: ENTRIES[family][1] for family in selected(h)}
    return refs


# After the first full read, only the numbers some drive lists are read again (an absent number costs a ReadParameters scan).
LISTED = []
TEXTS = {}


def safety_parameters(h, ref, family=None):
    """Every p/r 9300..10999 parameter of the drive object (Parameters and ReadParameters), name -> value text, paged.
    With family, the parameter texts are kept in TEXTS[family]."""
    values, offset = {}, 0
    while True:
        error, result = outcome(h, "drive_observe", {"hardwarePath": ref["hardwarePath"], "parameterNumbers": LISTED or SAFETY_NUMBERS, "maxItems": 2000, "parameterOffset": offset})
        require(error is None, "drive_observe failed: %s" % error)
        objects = [o for d in result["drives"] if d["hardwarePath"] == ref["hardwarePath"] for o in d["driveObjects"]
                   if all(o.get(k) == v for k, v in ref.items() if k != "hardwarePath")]
        require(len(objects) == 1, "drive_observe did not return the drive object %s" % ref)
        obj = objects[0]
        for p in obj["snapshot"]["parameters"]:
            value = p.get("value") or {}
            values[p["name"]] = value.get("text") if value.get("kind") == "scalar" else value.get("kind")
            if family is not None and "[" not in p["name"]:
                TEXTS.setdefault(family, {})[p["name"]] = ((p.get("metadata") or {}).get("parameterText"))
        if obj.get("nextParameterOffset") is None:
            return values
        offset = obj["nextParameterOffset"]


def capture(h, refs, label, texts=False):
    return h.stage("safety parameters " + label, lambda: {family: safety_parameters(h, ref, family if texts else None) for family, ref in refs.items()})


def first_capture(h, refs):
    if h.args.listed_from:
        # The listed numbers of an earlier full read: skips asking for every absent number of p/r 9300..10999.
        LISTED[:] = json.loads(h.args.listed_from.read_text(encoding="utf-8"))["listedSafetyNumbers"]
        h.report["listedSafetyNumbersFrom"] = h.args.listed_from.parent.name
    values = capture(h, refs, "after the drives were added", texts=True)
    LISTED[:] = sorted({int(name[1:].split("[")[0]) for rows in values.values() for name in rows if name[1:].split("[")[0].isdigit()})
    h.report["listedSafetyNumbers"] = LISTED
    h.report["safetyParameterTexts"] = TEXTS
    return values


def diff(before, after):
    result = {}
    for family in before:
        changed = {name: [before[family].get(name), after[family].get(name)] for name in sorted(set(before[family]) | set(after[family]))
                   if before[family].get(name) != after[family].get(name)}
        if changed:
            result[family] = changed
    return result


def preview(h, payload):
    error, prepared = outcome(h, "change_prepare", {"kind": KIND, "payload": payload, "includeDetails": True})
    return error, prepared


def apply_args(prepared, compile=False):
    return {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "idempotencyKey": "safetychecksum-" + uuid.uuid4().hex,
            "checkpointSave": True, "compile": compile, "save": True, "includeDetails": True}


def readback(content):
    for r in (content or {}).get("readbacks") or []:
        if r.get("role") == "drive-safety-checksum-readback":
            return r["safetyChecksum"]
    return None


def restore(h, prepared):
    restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
    require(restored["state"] == "restored", "change_restore: %s" % restored["state"])
    return {"state": restored["state"]}


def apply_case(h, refs, label, payload):
    """Prepare and apply one recalculation; record the native results, the change's comparison and the independent
    before/after read of every drive. A failed apply must be recovery_required and is restored from its checkpoint."""
    def run():
        before = {family: safety_parameters(h, ref) for family, ref in refs.items()}
        prepared = h.tool("change_prepare", {"kind": KIND, "payload": payload})
        plan = prepared["preview"]["safetyChecksum"]
        require(plan["nativeCall"].startswith("none"), "The preview must not call UpdateCheckSums")
        dispatch = {"kind": KIND, "changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "state": "dispatching"}
        h.report["mutations"].append(dispatch)
        h.persist()
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": apply_args(prepared)})
        record = {"previewRows": plan["rows"], "eligibleCount": plan["eligibleCount"]}
        if result.get("isError"):
            error = (result.get("structuredContent") or {}).get("error") or {}
            status = h.tool("change_status", {"changeId": prepared["changeId"]})
            record.update(applied=False, error={k: error.get(k) for k in ("code", "message")}, state=status["state"],
                          readback=readback(status.get("change") or status) or readback(error.get("details")))
            require(status["state"] == "recovery_required", "A failed apply left %s" % status["state"])
            after = {family: safety_parameters(h, ref) for family, ref in refs.items()}
            record["observedChanges"] = diff(before, after)
            record["restore"] = restore(h, prepared)
            dispatch["state"] = "restored"
            restored = {family: safety_parameters(h, ref) for family, ref in refs.items()}
            record["afterRestoreChanges"] = diff(before, restored)
            require(not record["afterRestoreChanges"], "The restore left changes: %s" % record["afterRestoreChanges"])
        else:
            content = result["structuredContent"]
            require(content["state"] == "applied", "change_apply: %s" % content["state"])
            dispatch["state"] = "applied"
            rb = readback(content)
            record.update(applied=True, state=content["state"], stages=content.get("stages"), compile=content.get("compile"), readback=rb)
            after = {family: safety_parameters(h, ref) for family, ref in refs.items()}
            record["observedChanges"] = diff(before, after)
            rows = rb["rows"]
            require(all(r["outcome"] in ("recalculated", "ineligible") for r in rows), "Applied with a failed row: %s" % rows)
            require(all(r.get("nativeResult") is True for r in rows if r["eligible"]), "Applied without a native true: %s" % rows)
            # Only the targets may change, and only in their checksum parameters.
            targeted = {f for f, ref in refs.items() for r in rows if r["eligible"] and r["hardwarePath"] == ref["hardwarePath"]}
            others = set(record["observedChanges"]) - targeted
            require(not others, "Drives no row targets changed: %s" % sorted(others))
        h.persist()
        return record
    return h.stage(label, run)


def refusals(h, refs):
    # The G120C PN answers SafetyCommissioning with an object, and reading it twice preceded the end of the owned TIA process
    # (runs sc_b12204d1, sc_dd2bf918); the worker now reads it only where FunctionInUse marks a third-generation drive object.
    if "G120C" in refs:
        h.refuse("refuse G120C PN as not third-generation", KIND, refs["G120C"], "UnsupportedCapability", "not a third-generation", project=False)
    if "S120" in refs:
        h.refuse("refuse the S120 Integrated as not third-generation", KIND, refs["S120"], "UnsupportedCapability", "not a third-generation", project=False)
    ineligible = [refs[f] for f in ("G120C", "S120") if f in refs]
    if ineligible:
        h.refuse("refuse an empty selection without emptyAcknowledged", KIND, {"items": ineligible}, "UnsupportedCapability", "emptyAcknowledged", project=False)
    third = next((refs[f] for f in ("S210", "G220", "S200", "S220") if f in refs), None)
    if third is None:
        return
    h.refuse("refuse the same drive object twice", KIND, {"items": [third, third]}, "InvalidRequest", "the same drive object", project=False)
    h.refuse("refuse an unknown drive object", KIND, {"hardwarePath": third["hardwarePath"], "driveObjectIndex" if "driveObjectIndex" in third else "driveObjectNumber": 99},
             "DriveObjectNotFound", project=False)
    h.refuse("refuse an unknown hardware path", KIND, {"hardwarePath": third["hardwarePath"] + "Missing", "driveObjectNumber": 1}, "HardwareNotFound", project=False)
    h.refuse("refuse a parameter list", KIND, {**third, "parameters": ["p9601"]}, "InvalidRequest", "unknown fields", project=False)

    def compile_refused():
        prepared = h.tool("change_prepare", {"kind": KIND, "payload": third})
        error = h.call_error("change_apply", apply_args(prepared, compile=True))
        require(error.get("code") == "InvalidRequest" and "compile=false" in (error.get("message") or ""), "compile=true: %s" % error)
        status = h.tool("change_status", {"changeId": prepared["changeId"]})
        require(status["state"] == "prepared", "compile=true left %s" % status["state"])
        return {"code": error.get("code"), "message": error.get("message"), "state": status["state"]}
    h.report["compileRefused"] = h.stage("refuse compile=true at apply", compile_refused)


def families(h, refs):
    rows = {}
    for family, ref in refs.items():
        error, prepared = preview(h, ref)
        rows[family] = {"error": {k: error.get(k) for k in ("code", "message")}} if error else {"row": prepared["preview"]["safetyChecksum"]["rows"][0]}
        rows[family]["at"] = time.strftime("%H:%M:%S")
        h.persist()
    h.report["familyPreview"] = rows
    return rows


def empty_selection(h, refs):
    def run():
        prepared = h.tool("change_prepare", {"kind": KIND, "payload": {"items": [refs[f] for f in ("G120C", "S120") if f in refs], "emptyAcknowledged": True}})
        plan = prepared["preview"]["safetyChecksum"]
        require(plan["eligibleCount"] == 0 and not any(r["eligible"] for r in plan["rows"]), "Empty plan: %s" % plan)
        h.report["mutations"].append({"kind": KIND, "changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "state": "dispatching"})
        applied = h.tool("change_apply", apply_args(prepared))
        require(applied["state"] == "applied", "Empty apply: %s" % applied["state"])
        h.report["mutations"][-1]["state"] = "applied"
        rows = readback(applied)["rows"]
        require(all(r["outcome"] == "ineligible" and "nativeResult" not in r for r in rows), "The empty apply called the service: %s" % rows)
        return {"preview": plan, "readbackRows": rows, "warnings": prepared["preview"]["warnings"]}
    h.report["emptyAcknowledged"] = h.stage("an acknowledged empty selection applies without a native call", run)


def stale(h, refs):
    g220 = refs["G220"]

    def run():
        prepared = h.tool("change_prepare", {"kind": KIND, "payload": g220})
        # A competing change of the same drive object: the basic positioner adds and resets parameters.
        competing = h.apply("drive_function_in_use_set", {**g220, "function": "BasicPositioner", "state": "active", "acknowledgeCommissioningEffect": True})
        error = h.call_error("change_apply", apply_args(prepared))
        require(error.get("code") in ("StaleRevision", "PreviewStale"), "Stale preview: %s" % error)
        status = h.tool("change_status", {"changeId": prepared["changeId"]})
        back = h.apply("drive_function_in_use_set", {**g220, "function": "BasicPositioner", "state": "inactive", "acknowledgeCommissioningEffect": True})
        return {"code": error.get("code"), "message": error.get("message"), "state": status["state"], "competingState": competing["state"], "backState": back["state"]}
    h.report["stalePreview"] = h.stage("refuse a stale preview after a competing change", run)


def body(h):
    def gate():
        error = h.call_error("change_prepare", {"kind": KIND, "payload": {"hardwarePath": "/projects/X/devices/D/items/D", "driveObjectNumber": 1}})
        require(error.get("code") == "SafetyChangesDisabled", "Gate: %s" % error)
        return {k: error.get(k) for k in ("code", "message")}
    h.report["gate"] = h.stage("the Host without --enable-safety-changes refuses the kind before the worker", gate)
    h.args.host_args = ("--enable-safety-changes",)
    h.connect()
    h.owned_scratch("drive safety checksum")
    h.watch_owned_tia()
    refs = add_drives(h)
    h.report["initialSafetyParameters"] = first_capture(h, refs)
    previews = families(h, refs)
    refusals(h, refs)
    eligible = [f for f, r in previews.items() if r.get("row", {}).get("eligible")]
    h.report["eligibleFamilies"] = eligible
    h.report["applies"] = {}
    # --apply splits the per-family applies over shorter runs (the owned TIA is sometimes ended from outside).
    for family in [f for f in eligible if not h.args.apply or f in h.args.apply]:
        h.report["applies"][family] = apply_case(h, refs, "recalculate the " + family, refs[family])
    if h.args.no_extras:
        h.report["finalSafetyParameters"] = capture(h, refs, "at the end")
        return
    if len(eligible) >= 2:
        h.report["batch"] = apply_case(h, refs, "recalculate a batch with an ineligible row", {"items": [refs[f] for f in eligible[:2]] + [refs[f] for f in ("S120",) if f in refs]})
    if "G120C" in refs or "S120" in refs:
        empty_selection(h, refs)
    if "G220" in eligible:
        stale(h, refs)
    h.report["finalSafetyParameters"] = capture(h, refs, "at the end")


def body_qualification(h):
    h.args.host_args = ("--enable-safety-changes",)
    h.connect()
    h.owned_scratch("drive safety checksum (qualification build)")
    h.watch_owned_tia()
    refs = add_drives(h)
    h.report["initialSafetyParameters"] = first_capture(h, refs)
    target = os.environ.get("TIAMCP_SAFETY_CHECKSUM_FAIL_BEFORE_CALL")
    family = next(f for f in refs if "/devices/Drv%s/" % f in target)

    def interrupted():
        # The fixture writes at prepare, before the checkpoint: the restore returns to the state after the prepare.
        prepared = h.tool("change_prepare", {"kind": KIND, "payload": refs[family]})
        before = {f: safety_parameters(h, refs[f]) for f in refs}
        h.report["mutations"].append({"kind": KIND, "changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "state": "dispatching"})
        error = h.call_error("change_apply", apply_args(prepared))
        status = h.tool("change_status", {"changeId": prepared["changeId"]})
        require(error.get("code") == "QualificationFaultInjected" and status["state"] == "recovery_required", "Interruption: %s %s" % (error, status["state"]))
        result = {"code": error.get("code"), "message": error.get("message"), "state": status["state"], "stages": status.get("stages"), "restore": restore(h, prepared)}
        h.report["mutations"][-1]["state"] = "restored"
        result["changesAfterRestore"] = diff(before, {f: safety_parameters(h, refs[f]) for f in refs})
        require(not result["changesAfterRestore"], "Changes after restore: %s" % result["changesAfterRestore"])
        return result
    h.report["interruption"] = h.stage("an interruption after the checkpoint leaves a restorable change", interrupted)
    fixture = os.environ.get("TIAMCP_SAFETY_CHECKSUM_FIXTURE", "")
    h.report["fixture"] = {}
    for fam in [f for f in ("G220", "S210", "S200", "S220") if "/devices/Drv%s/" % f in fixture and f in refs]:
        def configured(fam=fam):
            before = h.report["initialSafetyParameters"][fam]
            error, prepared = preview(h, refs[fam])
            record = {"before": {k: before.get(k) for k in ("p9601", "p9604", "p10000", "r9798", "p9799")}}
            if error:
                record["prepareError"] = {k: error.get(k) for k in ("code", "message")}
                return record
            record["fixture"] = prepared["preview"].get("qualificationFixture")
            record["afterFixture"] = {k: v for k, v in safety_parameters(h, refs[fam]).items() if before.get(k) != v}
            return record
        h.report["fixture"][fam] = h.stage("write the Safety Integrated enable fixture on the " + fam, configured)
        h.report["fixture"][fam]["apply"] = apply_case(h, {fam: refs[fam]}, "recalculate the configured " + fam, refs[fam])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--qualification-worker", type=Path, help="A worker built with -p:DriveSafetyChecksumQualification=true, for run B")
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--skip-standard", action="store_true", help="Run only run B")
    parser.add_argument("--apply", type=lambda text: text.split(","), help="Run A applies only these families (comma-separated; none for no family apply)")
    parser.add_argument("--families", type=lambda text: text.split(","), help="Add only these families (comma-separated)")
    parser.add_argument("--listed-from", type=Path, help="A qualification.json whose listedSafetyNumbers the first read uses")
    parser.add_argument("--no-extras", action="store_true", help="Run A skips the batch, empty-selection and stale cases")
    parser.add_argument("--fixture", default="p9604=1", help="The parameter assignment run B writes (qualification build only); p9604 is SI Freigabe on third-generation drives")
    args = parser.parse_args()
    args.runner = __file__
    if not args.skip_standard:
        Harness(args, "sc_", "#353 drive_safety_checksum_recalculate on SINAMICS G220, S210, S200, S220, S120 Integrated and G120C PN in one owned scratch CPU 1511-1 PN",
                LIMITATIONS, []).run(body)
    if args.qualification_worker:
        # The injected failure and the fixture name different drives: a worker with the fault armed fails every apply on its target.
        os.environ["TIAMCP_SAFETY_CHECKSUM_FAIL_BEFORE_CALL"] = "/devices/DrvS200/"
        os.environ["TIAMCP_SAFETY_CHECKSUM_FIXTURE"] = "/devices/DrvG220/|/devices/DrvS210/|/devices/DrvS220/|" + args.fixture
        args.worker = args.qualification_worker
        Harness(args, "sq_", "#353 drive_safety_checksum_recalculate interruption and Safety Integrated fixture (DriveSafetyChecksumQualification build)",
                LIMITATIONS, []).run(body_qualification)
