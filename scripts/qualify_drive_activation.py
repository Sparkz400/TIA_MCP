"""Qualify drive_activation_set and drive_function_in_use_set natively in one owned scratch CPU 1511-1 PN.

Five drives are added from the catalog entries the 8 December 2026 family probe used (SINAMICS G220 V6.6, S210 V6.4,
S220 V6.6, the S120 Integrated of a SIMATIC Drive Controller V5.2.3 and a G120C PN 4.7.14) and the project compiled.
Per the probe, the S220 and S120 change their activation state, the G220 and S200 refuse deactivating their only drive
object (ChangeActivationState returns false), the G120C and S210 expose no DriveObjectActivation; FunctionInUse works on
the G220 (basic positioner and technology controller) and on the S210 (basic positioner only).

Typed refusals change nothing: a missing acknowledgeCommissioningEffect, a drive without DriveObjectActivation (G120C,
S210) or FunctionInUse (G120C), Safety Integrated names, an unknown function, stale expected states, a change that would
change nothing, a duplicate row and batches whose second row is refused. Activation: a batch deactivates the S220 and
the S120 with checkpoint, device compile and save, is read back (no cascade) and restored from its checkpoint; a preview
prepared before a competing change refuses at apply; the S220 is activated again; deactivatedAndNotPresent is tried on
the S120 and set back (or Startdrive's refusal restored). Function in use: the G220's basic positioner is activated and
deactivated with readback and side-effect record. Recovery: an activation batch (S220, then G220) and a function batch
(G220 technology controller, then S210's, which V21 refuses) fail at their second row; the first row is compensated, the
change is recovery_required and change_restore returns the project to its checkpoint.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from library_native_harness import Harness, require
from qualify_drives import handle, outcome

ACTIVATION = "drive_activation_set"
FUNCTION = "drive_function_in_use_set"
ACK = {"acknowledgeCommissioningEffect": True}
NOTHING = "nothing would change"
# The catalog entries of the family probe (C:/lq/373/pr_8a907aee, 8 December 2026), keyed by device suffix.
ENTRIES = {
    "G220": ("G220", "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220"),
    "S210": ("S210", "OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210"),
    "S220": ("S220", "OrderNumber:6SL5140-3MA00-0Axx/V6.6/S220"),
    "S120": ("S120", "OrderNumber:6ES7615-xDS1x-0xxx/V5.2.3/S120"),
    "G120C": ("G120C PN", "OrderNumber:6SL3210-1KE32-4UF1/4.7.14"),
}


def add_drives(h):
    for family, (text, identifier) in ENTRIES.items():
        found = [e for e in h.tool("hardware_catalog_search", {"filter": text, "maxItems": 400})["entries"] if e.get("typeIdentifier") == identifier]
        require(found, "The installed catalog lacks " + identifier)
        device = "Drv" + family
        # Deferred: the drives compile together afterwards.
        h.apply_prepared("hardware_add", h.prepare("hardware_add", {"typeIdentifier": identifier, "deviceName": device, "itemName": device + "Item"}), deferred=True)
    h.apply("project_compile", {})
    error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1]})
    require(error is None, "drive_observe failed: %s" % error)
    refs = {}
    for family in ENTRIES:
        rows = [(d, o) for d in observed["drives"] if "/devices/Drv%s/" % family in d["hardwarePath"] + "/" for o in d["driveObjects"]]
        require(rows, "drive_observe lists no drive object of the %s" % family)
        drive, obj = rows[0]
        refs[family] = {"hardwarePath": drive["hardwarePath"], **handle(obj)}
    h.report["driveObjects"] = refs
    return refs


def preview_rows(h, kind, payload):
    error, prepared = outcome(h, "change_prepare", {"kind": kind, "payload": payload, "includeDetails": True})
    return error, (((prepared.get("preview") or {}).get("activationChange" if kind == ACTIVATION else "functionChange") or {}).get("rows") if not error else None)


def activation(h, ref):
    """The activation state as a preview reads it (nothing is applied)."""
    error, rows = preview_rows(h, ACTIVATION, {**ref, "state": "active", **ACK})
    if error:
        require(error.get("code") == "InvalidRequest" and NOTHING in error.get("message", ""), "Activation state unreadable: %s" % error)
        return "active"
    return rows[0]["before"]


def function_state(h, ref, function):
    error, rows = preview_rows(h, FUNCTION, {**ref, "function": function, "state": "active", **ACK})
    if error:
        require(error.get("code") == "InvalidRequest" and NOTHING in error.get("message", ""), "Function state unreadable: %s" % error)
        return "active"
    return rows[0]["before"]


def states(h, refs, families):
    return {family: activation(h, refs[family]) for family in families}


def readback(applied, role):
    return next(r for r in applied["readbacks"] if r["role"] == role)


def restore(h, prepared):
    restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
    require(restored["state"] == "restored", "change_restore: %s" % restored["state"])
    return {"state": restored["state"], "stages": restored.get("stages")}


def refusals(h, refs):
    g220, s220, g120c, s210 = refs["G220"], refs["S220"], refs["G120C"], refs["S210"]
    h.refuse("refuse a missing acknowledgement", ACTIVATION, {**s220, "state": "inactive"}, "InvalidRequest", "acknowledgeCommissioningEffect")
    h.refuse("refuse activation on a drive without DriveObjectActivation (G120C)", ACTIVATION, {**g120c, "state": "inactive", **ACK}, "UnsupportedCapability", "DriveObjectActivation")
    h.refuse("refuse activation on a drive without DriveObjectActivation (S210)", ACTIVATION, {**s210, "state": "inactive", **ACK}, "UnsupportedCapability", "DriveObjectActivation")
    h.refuse("refuse a function on a drive without FunctionInUse (G120C)", FUNCTION, {**g120c, "function": "BasicPositioner", "state": "active", **ACK}, "UnsupportedCapability", "FunctionInUse")
    h.refuse("refuse a Safety Integrated function", FUNCTION, {**g220, "function": "SafeStop1", "state": "active", **ACK}, "SafetyBoundary")
    h.refuse("refuse the Safety Integrated axis type", FUNCTION, {**g220, "function": "SetSIAxisType", "state": "active", **ACK}, "SafetyBoundary")
    h.refuse("refuse an unknown function", FUNCTION, {**g220, "function": "Homing", "state": "active", **ACK}, "UnsupportedCapability", "BasicPositioner")
    h.refuse("refuse a stale expectedState", ACTIVATION, {**s220, "state": "inactive", "expectedState": "inactive", **ACK}, "ExpectedValueMismatch")
    h.refuse("refuse a stale function expectedState", FUNCTION, {**g220, "function": "BasicPositioner", "state": "active", "expectedState": "active", **ACK}, "ExpectedValueMismatch")
    h.refuse("refuse a change that changes nothing", ACTIVATION, {**s220, "state": "active", **ACK}, "InvalidRequest", NOTHING)
    h.refuse("refuse a duplicate batch row", ACTIVATION, {"items": [{**s220, "state": "inactive"}, {**s220, "state": "inactive"}], **ACK}, "InvalidRequest", "the same")
    h.refuse("refuse a batch whose second row is refused", ACTIVATION,
             {"items": [{**s220, "state": "inactive"}, {**g120c, "state": "inactive"}], **ACK}, "UnsupportedCapability")
    h.refuse("refuse a batch function row on a drive without FunctionInUse", FUNCTION,
             {"items": [{**g220, "function": "BasicPositioner", "state": "active"}, {**g120c, "function": "BasicPositioner", "state": "active"}], **ACK}, "UnsupportedCapability")
    unchanged = h.stage("activation unchanged by the refusals", lambda: states(h, refs, ("S220", "S120", "G220")))
    require(unchanged == {"S220": "active", "S120": "active", "G220": "active"}, "A refusal changed an activation state: %s" % unchanged)


def activation_cycle(h, refs):
    s220, s120 = refs["S220"], refs["S120"]
    # Batch: both rows are preflighted, then deactivated with checkpoint, device compile and save.
    batch = h.prepare(ACTIVATION, {"items": [{**s220, "state": "inactive", "expectedState": "active"}, {**s120, "state": "inactive", "expectedState": "active"}], **ACK})
    h.report["batchPreview"] = {"activationChange": batch["preview"]["activationChange"], "warnings": batch["preview"]["warnings"]}
    applied = h.apply_prepared(ACTIVATION, batch)
    rb = readback(applied, "drive-activation-readback")["activation"]["readback"]
    require([t["after"] for t in rb["targets"]] == ["inactive", "inactive"] and rb["cascade"] == [], "Deactivation readback: %s" % rb)
    status = h.tool("change_status", {"changeId": batch["changeId"]})
    require(status["state"] == "applied", "change_status: %s" % status["state"])
    after = h.stage("both drive objects read inactive", lambda: states(h, refs, ("S220", "S120")))
    require(after == {"S220": "inactive", "S120": "inactive"}, "Deactivation readback: %s" % after)
    h.report["deactivation"] = {"readback": rb, "stages": applied["stages"], "compile": applied.get("compile"), "states": after}
    h.report["deactivationRestore"] = h.stage("restore the deactivation from its checkpoint", lambda: restore(h, batch))
    restored = h.stage("both drive objects read active after restore", lambda: states(h, refs, ("S220", "S120")))
    require(restored == {"S220": "active", "S120": "active"}, "The restore left: %s" % restored)

    # A preview prepared before a competing change refuses at apply.
    stale = h.prepare(ACTIVATION, {**s220, "state": "inactive", **ACK})
    competing = h.apply(ACTIVATION, {**s220, "state": "inactive", "expectedState": "active", **ACK})
    h.report["competing"] = readback(competing, "drive-activation-readback")["activation"]["readback"]

    def refused():
        error = h.call_error("change_apply", h.apply_args(stale))
        require(error.get("code") in ("StaleRevision", "PreviewStale"), "Stale preview: %s" % error)
        return {k: error.get(k) for k in ("code", "message")}
    h.report["stalePreview"] = h.stage("refuse the stale preview", refused)
    activated = h.apply(ACTIVATION, {**s220, "state": "active", "expectedState": "inactive", **ACK})
    h.report["activation"] = {"readback": readback(activated, "drive-activation-readback")["activation"]["readback"], "compile": activated.get("compile")}
    require(h.stage("the S220 reads active", lambda: activation(h, s220)) == "active", "The S220 did not read active")

    # The third state on the S120, then back; a Startdrive refusal is recorded and restored, not hidden.
    def not_present():
        prepared = h.prepare(ACTIVATION, {**s120, "state": "deactivatedAndNotPresent", "expectedState": "active", **ACK})
        result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        if result.get("isError"):
            error = (result.get("structuredContent") or {}).get("error") or {}
            return {"applied": False, "error": {k: error.get(k) for k in ("code", "message")}, "restore": restore(h, prepared)}
        rb = readback(result["structuredContent"], "drive-activation-readback")["activation"]["readback"]
        state = activation(h, s120)
        back = h.apply(ACTIVATION, {**s120, "state": "active", "expectedState": state, **ACK})
        return {"applied": True, "readback": rb, "stateRead": state, "back": readback(back, "drive-activation-readback")["activation"]["readback"]}
    h.report["notPresent"] = h.stage("deactivatedAndNotPresent on the S120 and back", not_present)
    require(h.stage("the S120 reads active", lambda: activation(h, s120)) == "active", "The S120 did not read active")


def function_cycle(h, refs):
    g220 = refs["G220"]
    require(h.stage("the G220 basic positioner reads inactive", lambda: function_state(h, g220, "BasicPositioner")) == "inactive", "Basic positioner is not inactive")
    for state, before in (("active", "inactive"), ("inactive", "active")):
        prepared = h.prepare(FUNCTION, {**g220, "function": "BasicPositioner", "state": state, "expectedState": before, **ACK})
        applied = h.apply_prepared(FUNCTION, prepared)
        side = readback(applied, "drive-function-side-effects")["targets"][0]["sideEffects"]
        row = readback(applied, "drive-function-readback")["function"]["readback"]
        require(row["targets"][0]["after"] == state, "Function readback: %s" % row)
        read = h.stage("the G220 basic positioner reads " + state, lambda: function_state(h, g220, "BasicPositioner"))
        require(read == state, "Basic positioner reads %s" % read)
        h.report["basicPositioner_" + state] = {"readback": row, "changedCount": side["changedCount"], "complete": side["complete"],
                                                 "changedSample": [c["name"] for c in side["changed"]][:40], "compile": applied.get("compile")}


def failed_apply(h, kind, payload, label):
    """An apply that Startdrive refuses at its second row: recovery_required, then change_restore from the checkpoint."""
    prepared = h.prepare(kind, payload)
    dispatch = {"kind": kind, "changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "state": "dispatching"}
    h.report["mutations"].append(dispatch)

    def failed():
        error = h.call_error("change_apply", h.apply_args(prepared))
        status = h.tool("change_status", {"changeId": prepared["changeId"]})
        require(status["state"] == "recovery_required", "Failed apply left %s" % status["state"])
        dispatch["state"] = status["state"]
        return {"code": error.get("code"), "message": error.get("message"), "state": status["state"]}
    result = {"failure": h.stage(label + " fails at its second row", failed)}
    result["restore"] = h.stage("restore " + label + " from its checkpoint", lambda: restore(h, prepared))
    dispatch["state"] = "restored"
    return result


def failure_recovery(h, refs):
    g220, s210, s220 = refs["G220"], refs["S210"], refs["S220"]
    # V21 returns false for ChangeActivationState(Deactivate) on the G220's only drive object.
    h.report["activationFailure"] = failed_apply(h, ACTIVATION, {"items": [{**s220, "state": "inactive", "expectedState": "active"}, {**g220, "state": "inactive"}], **ACK},
                                                 "the S220 + G220 deactivation")
    require("returned false" in (h.report["activationFailure"]["failure"]["message"] or ""), "Unexpected activation failure: %s" % h.report["activationFailure"])
    recovered = h.stage("activation after recovery", lambda: states(h, refs, ("S220", "G220")))
    require(recovered == {"S220": "active", "G220": "active"}, "States differ after recovery: %s" % recovered)
    # V21 refuses TechnologyController on the S210 at apply.
    require(function_state(h, g220, "TechnologyController") == "inactive", "Technology controller is not inactive")
    h.report["functionFailure"] = failed_apply(h, FUNCTION, {"items": [{**g220, "function": "TechnologyController", "state": "active", "expectedState": "inactive"},
                                                                        {**s210, "function": "TechnologyController", "state": "active"}], **ACK},
                                               "the G220 + S210 technology controller")
    read = h.stage("the G220 technology controller reads inactive after restore", lambda: function_state(h, g220, "TechnologyController"))
    require(read == "inactive", "Technology controller reads %s after restore" % read)


def body(h):
    h.owned_scratch("drive activation")
    h.watch_owned_tia()
    refs = add_drives(h)
    refusals(h, refs)
    activation_cycle(h, refs)
    function_cycle(h, refs)
    failure_recovery(h, refs)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "da_", "D10 drive_activation_set and drive_function_in_use_set on SINAMICS G220, S210, S220, S120 Integrated and G120C in one owned scratch CPU 1511-1 PN", [
        "One drive each from the catalog entries of the 8 December family probe, one drive object each and none connected to the CPU; "
        "no multi-axis container, so the cascade list is checked empty.",
        "Offline engineering only; no online activation, download, RAM-to-ROM or motion. Functions: BasicPositioner and TechnologyController only.",
        "The injected failures are natural: V21 returns false for deactivating the G220's only drive object and refuses TechnologyController on the S210."], []).run(body)
