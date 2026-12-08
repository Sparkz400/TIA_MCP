"""Qualify the routine runner (#360) natively in one owned scratch CPU 1511-1 PN with an added SINAMICS G120C PN.

Through the MCP Host (routine_run, routine_status):
- A three-step routine (tag_table_create, tag_create in that table, drive_parameter_set p1120 with its expected value)
  applies every step through change_prepare/change_apply with its own changeId and idempotency key <runId>/<stepId>,
  then saves once: one save_finished record, saved=true, the project unmodified afterwards, the earlier steps persisted
  by the next step's checkpoint and the last by the final save. Every changeId reads back as applied (change_status), its
  change journal carries the run's key, the tag table and the parameter read back, and routine_status returns the
  retained journal's summary.
- A failing middle step (drive_parameter_set of a parameter that does not exist) with continueOnFailure true: the run
  continues, saves once and reports completedWithFailures; with continueOnFailure false: the run halts, skips the last
  step and the save, and the earlier step stays unsaved in memory.
- A dry run prepares without applying; an invalid routine (drive_observe as a step) and a project that is not open are
  refused before anything runs.
Through the Host verb (TiaMcp.Host.exe --routine): after the MCP session closes the scratch project without its unsaved
edit, a routine runs against it with --open (exit 0, saved once), a failing required step exits 1 without saving and an
invalid routine exits 2 without starting a worker. The project is then reopened through MCP to read the CLI's saved state.
The run passes only if the first owned TIA process exits after detach and Host close.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import subprocess
from pathlib import Path

from library_native_harness import Harness, require
from qualify_drives import add_drive, handle, observe, parameter_rows, scalar

LIMITATIONS = [
    "One owned scratch CPU 1511-1 PN V4.1 with one SINAMICS G120C PN (not connected to the CPU's IO system); the routines use "
    "tag_table_create, tag_create and drive_parameter_set (p1120) only. Other change kinds run through the same change_prepare/"
    "change_apply code but are not exercised in a routine here.",
    "The failing step fails at change_prepare (ParameterNotFound). A step failing during change_apply (not_applied, rolled_back or "
    "recovery_required) and a Host or worker crash during a run are covered by offline tests only.",
    "The CLI runs against a worker-owned instance (--open). --attach to a running user-owned TIA is covered by offline tests only "
    "(it refuses save \"once\" before any step: project_save saves owned instances only).",
    "Offline engineering only; no online values, download or RAM-to-ROM.",
]


def call(h, name, arguments):
    """A tool call whose refusal is returned, not raised: (structured result, isError)."""
    result = h.client.request("tools/call", {"name": name, "arguments": arguments})
    return result.get("structuredContent") or {}, result.get("isError") is True


def routine(name, steps, **extra):
    return {"schemaVersion": 1, "name": name, "steps": steps, **extra}


def journal_records(path):
    return [json.loads(line) for line in Path(path).read_text(encoding="utf-8").splitlines() if line]


def steps_by_id(summary):
    return {s["id"]: s for s in summary["steps"]}


def project_state(h):
    status = h.tool("tia_session_status")
    require(len(status["projects"]) == 1, "Expected one open project: %s" % status["projects"])
    return status["projects"][0]


def tag_tables(h, plc):
    return sorted(t["path"] for t in h.tool("software_inspect", {"plcPath": plc, "maxItems": 2000}).get("tagTables", []))


def parameter(h, path, ref, row):
    return next(p for p in parameter_rows(h, path, ref, [row["number"]]) if p["name"] == row["name"])["value"]


def body(h):
    plc = h.owned_scratch("routine")
    h.watch_owned_tia()
    add_drive(h)
    h.apply("project_compile", {})
    observed = h.stage("drive_observe after compile and save", lambda: observe(h))
    require(len(observed["drives"]) == 1 and observed["drives"][0]["driveObjects"], "Expected one drive with readable drive objects: %s" % observed)
    path = observed["drives"][0]["hardwarePath"]
    ref = handle(observed["drives"][0]["driveObjects"][0])
    row = h.stage("read p1120", lambda: scalar(parameter_rows(h, path, ref, [1120])))
    require(row is not None and row["name"].startswith("p1120"), "No scalar p1120 row: %s" % row)
    h.report["drive"].update({"hardwarePath": path, **ref, "parameter": row["name"], "before": row["value"]})
    before = row["value"]
    value = 12.5 if before["text"] != "12.5" else 13.5
    ramp = {"hardwarePath": path, **ref, "parameters": [{"name": row["name"], "expected": before, "value": value}]}
    missing = {"hardwarePath": path, **ref, "parameters": [{"name": "p99999", "expected": before, "value": value}]}
    project = project_state(h)
    h.report["project"] = {"name": project["name"], "path": project["path"]}
    require(project["isModified"] is False, "The scratch project must start saved")

    # 1. Three steps, one final save.
    first = routine("routine-three-steps", [
        {"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineA"}},
        {"id": "tag", "kind": "tag_create", "payload": {"tagTableName": "RoutineA", "name": "RoutineReady", "dataTypeName": "Bool", "logicalAddress": "%M100.0"}},
        {"id": "ramp", "kind": "drive_parameter_set", "payload": ramp}])

    def three_steps():
        summary = h.tool("routine_run", {"routine": first})
        steps = steps_by_id(summary)
        require(summary["outcome"] == "completed" and summary["exitCode"] == 0, "Outcome %s" % summary.get("outcome"))
        require(summary["applied"] == ["table", "tag", "ramp"] and not summary["failed"] and not summary["skipped"], "Step states %s" % summary["steps"])
        ids = [steps[s]["changeId"] for s in ("table", "tag", "ramp")]
        require(len(set(ids)) == 3, "Expected one changeId per step: %s" % ids)
        require(all(steps[s]["idempotencyKey"] == summary["runId"] + "/" + s for s in steps), "Idempotency keys are not <runId>/<stepId>")
        save = summary["save"]
        require(save["performed"] is True and save["saved"] is True and save["modifiedBefore"] is True and save["isModifiedAfter"] is False, "Final save %s" % save)
        require([steps[s]["persistence"] for s in ("table", "tag", "ramp")] == ["checkpointSaveOf:tag", "checkpointSaveOf:ramp", "finalSave"],
                "Persistence %s" % [steps[s].get("persistence") for s in steps])
        require(all(steps[s]["savedAfterApply"] is False for s in steps), "A step saved after its apply")
        records = journal_records(summary["journalPath"])
        kinds = [r["record"] for r in records]
        require(kinds.count("save_finished") == 1 and kinds.count("step_prepared") == 3 and kinds.count("step_finished") == 3 and kinds[-1] == "run_finished",
                "Journal records %s" % kinds)
        copy = Path(summary["routine"]["retainedCopy"]).read_bytes()
        require(hashlib.sha256(copy).hexdigest() == summary["routine"]["sha256"], "Retained routine copy differs from its digest")
        return summary

    summary = h.stage("routine_run: three steps saved once", three_steps)
    h.report["threeSteps"] = summary

    def three_steps_after():
        require(project_state(h)["isModified"] is False, "The project is modified after the final save")
        statuses = {}
        for step in summary["steps"]:
            status = h.tool("change_status", {"changeId": step["changeId"]})
            require(status["state"] == "applied", "change_status of %s: %s" % (step["id"], status["state"]))
            journal = json.loads(Path(step["changeJournalPath"]).read_text(encoding="utf-8"))
            require(journal["idempotencyKey"] == step["idempotencyKey"] and journal["kind"] == step["kind"], "Change journal of %s" % step["id"])
            statuses[step["id"]] = {"changeId": step["changeId"], "state": status["state"], "idempotencyKey": journal["idempotencyKey"]}
        tables = tag_tables(h, plc)
        require(any(t.endswith("RoutineA") for t in tables), "RoutineA tag table missing: %s" % tables)
        after = parameter(h, path, ref, row)
        require(after["text"] == str(value), "Parameter readback %s differs from %s" % (after, value))
        retained = h.tool("routine_status", {"runId": summary["runId"]})
        require(retained["interrupted"] is False and retained["outcome"] == "completed" and retained["steps"] == summary["steps"], "routine_status differs from the run")
        listed = h.tool("routine_status", {})
        require(listed["runs"][0]["runId"] == summary["runId"], "routine_status list")
        return {"changes": statuses, "parameterAfter": after, "tagTables": tables, "journalRecords": retained["journalRecords"]}

    h.report["threeStepsReadback"] = h.stage("read back the three steps, change_status and routine_status", three_steps_after)

    # 2. A failing middle step that continues.
    second = routine("routine-continue", [
        {"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineB"}},
        {"id": "missing", "kind": "drive_parameter_set", "payload": missing, "continueOnFailure": True},
        {"id": "tag", "kind": "tag_create", "payload": {"tagTableName": "RoutineB", "name": "RoutineB_Ready", "dataTypeName": "Bool", "logicalAddress": "%M101.0"}}])

    def continues():
        result = h.tool("routine_run", {"routine": second})
        steps = steps_by_id(result)
        require(result["outcome"] == "completedWithFailures" and result["exitCode"] == 0, "Outcome %s" % result.get("outcome"))
        require(result["applied"] == ["table", "tag"] and result["failed"] == ["missing"], "Step states %s" % result["steps"])
        require(steps["missing"]["failure"]["phase"] == "prepare" and steps["missing"]["failure"]["code"] == "ParameterNotFound", "Failure %s" % steps["missing"]["failure"])
        require(result["save"]["performed"] is True and result["save"]["saved"] is True, "Save %s" % result["save"])
        require(steps["table"]["persistence"] == "checkpointSaveOf:tag" and steps["tag"]["persistence"] == "finalSave", "Persistence")
        require(project_state(h)["isModified"] is False, "Modified after the final save")
        return result

    h.report["continueOnFailureTrue"] = h.stage("routine_run: failing middle step with continueOnFailure true", continues)

    # 3. A failing middle step that stops the run.
    third = routine("routine-stop", [
        {"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineC"}},
        {"id": "missing", "kind": "drive_parameter_set", "payload": missing},
        {"id": "tag", "kind": "tag_create", "payload": {"tagTableName": "RoutineC", "name": "RoutineC_Ready", "dataTypeName": "Bool", "logicalAddress": "%M102.0"}}])

    def stops():
        result, error = call(h, "routine_run", {"routine": third})
        steps = steps_by_id(result)
        require(error and result["outcome"] == "failed" and result["exitCode"] == 1, "Outcome %s" % result.get("outcome"))
        require(result["applied"] == ["table"] and result["failed"] == ["missing"] and result["skipped"] == ["tag"], "Step states %s" % result["steps"])
        require(result["haltedAt"]["stepId"] == "missing" and steps["tag"]["state"] == "skipped", "Halt %s" % result["haltedAt"])
        require(result["save"]["performed"] is False and result["save"]["skippedReason"] == "requiredStepFailed", "Save %s" % result["save"])
        require(steps["table"]["persistence"] == "unsaved" and project_state(h)["isModified"] is True, "The applied first step must stay unsaved in memory")
        require("RoutineC" in str(tag_tables(h, plc)), "RoutineC was applied in memory")
        retained = h.tool("routine_status", {"runId": result["runId"]})
        require(retained["outcome"] == "failed" and retained["save"]["skippedReason"] == "requiredStepFailed", "routine_status of the halted run")
        return result

    h.report["continueOnFailureFalse"] = h.stage("routine_run: failing middle step with continueOnFailure false", stops)

    # 4. Dry run and refusals before anything runs.
    def dry_run():
        result = h.tool("routine_run", {"routine": routine("routine-dry", [{"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineD"}}]),
                                        "dryRun": True})
        require(result["prepared"] == ["table"] and not result["applied"] and result["save"]["skippedReason"] == "dryRun", "Dry run %s" % result["steps"])
        require("RoutineD" not in str(tag_tables(h, plc)), "A dry run applied a step")
        invalid, error = call(h, "routine_run", {"routine": routine("observe", [{"id": "observe", "kind": "drive_observe", "payload": {}}])})
        require(error and invalid["error"]["code"] == "InvalidRoutine" and "read tool" in invalid["error"]["problems"][0], "Invalid routine %s" % invalid)
        other, error = call(h, "routine_run", {"routine": routine("other", [{"id": "t", "kind": "tag_table_create", "payload": {"tagTableName": "X"}}], project={"projectName": "NotOpen"})})
        require(error and other["refusal"]["code"] == "RoutineProjectMismatch" and other["exitCode"] == 2 and other["steps"][0]["state"] == "not_run", "Mismatch %s" % other)
        return {"dryRun": result["steps"], "invalid": invalid["error"], "mismatch": other["refusal"]}

    h.report["refusals"] = h.stage("routine_run: dry run, invalid routine, project not open", dry_run)

    # 5. The Host verb against the same project in a worker-owned instance (--open).
    project_path = project["path"]
    h.stage("close the project without its unsaved RoutineC step", lambda: h.tool("project_close", {"discardUnsaved": True}))
    h.stage("detach the MCP session", lambda: h.tool("tia_detach", {"waitForExitSeconds": 120}))
    # The saved value is the three-step routine's (the halted run changed no parameter); the CLI sets a third value.
    cli_value = 14.5
    restore = {"hardwarePath": path, **ref, "parameters": [{"name": row["name"], "expected": h.report["threeStepsReadback"]["parameterAfter"], "value": cli_value}]}
    cli = h.report["cli"] = {}
    cli["succeeded"] = h.stage("--routine --open: two steps saved once (exit 0)", lambda: verb(h, "cli-ok", routine("cli-two-steps", [
        {"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineE"}},
        {"id": "ramp", "kind": "drive_parameter_set", "payload": restore}]), ["--open", project_path], 0,
        lambda s: s["outcome"] == "completed" and s["save"]["saved"] is True and s["applied"] == ["table", "ramp"] and s["connection"]["mode"] == "open"))
    cli["failed"] = h.stage("--routine --open: failing required step (exit 1, no save)", lambda: verb(h, "cli-fail", routine("cli-stop", [
        {"id": "table", "kind": "tag_table_create", "payload": {"tagTableName": "RoutineF"}},
        {"id": "missing", "kind": "drive_parameter_set", "payload": missing}]), ["--open", project_path], 1,
        lambda s: s["outcome"] == "failed" and s["save"]["performed"] is False and s["skipped"] == [] and s["failed"] == ["missing"]))
    cli["invalid"] = h.stage("--routine with an invalid routine (exit 2, no worker)", lambda: verb(h, "cli-invalid", routine("cli-invalid", [
        {"id": "observe", "kind": "drive_observe", "payload": {}}]), ["--open", project_path], 2, lambda s: s["error"]["code"] == "InvalidRoutine"))

    def reopened():
        h.tool("tia_start")
        h.reopen_project(project_path)
        tables = tag_tables(h, plc)
        require(any(t.endswith("RoutineE") for t in tables) and not any(t.endswith("RoutineF") for t in tables) and not any(t.endswith("RoutineC") for t in tables),
                "Saved tag tables after the CLI runs: %s" % tables)
        restored = parameter(h, path, ref, row)
        require(restored["text"] == str(cli_value), "The CLI's saved parameter %s differs from %s" % (restored, cli_value))
        return {"tagTables": tables, "parameter": restored}

    h.report["cliReopen"] = h.stage("reopen the project: the CLI's final save persisted, the failed run did not", reopened)


def verb(h, label, document, extra, expected, accept):
    """Run TiaMcp.Host.exe --routine with this run's worker and artifacts; returns the exit code and the JSON summary."""
    path = h.directory / (label + ".routine.json")
    path.write_text(json.dumps(document, indent=2), encoding="utf-8")
    command = [str(h.args.host.resolve()), "--routine", str(path), *extra, "--worker", str(h.args.worker.resolve()), "--artifacts", str(h.directory),
               "--timeout-seconds", "600"]
    completed = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", timeout=3600)
    (h.directory / (label + ".stderr.txt")).write_text(completed.stderr, encoding="utf-8")
    summary = json.loads(completed.stdout)
    (h.directory / (label + ".summary.json")).write_text(json.dumps(summary, indent=2), encoding="utf-8")
    require(completed.returncode == expected and summary["exitCode"] == expected, "%s exited %s, expected %s: %s" % (label, completed.returncode, expected, completed.stdout[-2000:]))
    require(accept(summary), "%s summary not as expected: %s" % (label, json.dumps(summary)[:4000]))
    return {"command": [Path(command[0]).name, *command[1:]], "exitCode": completed.returncode, "summary": summary,
            "routineSha256": hashlib.sha256(path.read_bytes()).hexdigest()}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "rt_", "Routine runner in one owned scratch CPU 1511-1 PN with a SINAMICS G120C PN", LIMITATIONS, []).run(body)
