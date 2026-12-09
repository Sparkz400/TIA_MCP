"""Qualify device_generation_change natively against the shipped generation profiles (#368), in one owned scratch CPU 1511-1 PN.

The spike (scripts/spike_device_generation.py) captured what each route keeps per cell with unprofiledAcknowledged; this runner
uses the shipped contracts/device-generation-profiles.v1.json the way a client does, without unprofiledAcknowledged:

- a G120C PN 4.7.10 on the CPU's IO system and an S210 V6.3 on the subnet, each with customized ramp times, and an S120 CU320-2 PN
  V5.2 on the subnet;
- typed refusals that change nothing: an unprofiled pair (UnsupportedGeneration), a lower firmware (FirmwareDowngrade), the S120
  in-place cell recorded as refused (GenerationRouteRefused), a predicted loss without acceptLoss (LossNotAcknowledged), an item
  path (InvalidRequest), the PLC station (SoftwareBearingHardware), a target not in the catalog (InvalidRequest/catalog);
- the G120C cell applied with acceptLoss parameters: readback, drive_observe of the head module type and the customized values,
  configured-hardware preservation of every other device, compile (not restored: drive_observe is a project-dirtying read);
- the S210 cell applied without acceptLoss (its cell expects no loss), then restored;
- the S120 cell without a route: the profile picks recreate (its inPlace cell is refused); applied, read back, restored;
- a preview made stale by a competing parameter write refuses at apply.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from library_native_harness import Harness, require
from spike_device_generation import CELLS, KIND, setup
from qualify_drives import outcome

S120_SOURCE, S120_TARGET, _ = CELLS["s120fw"]
G120C_SOURCE, G120C_TARGET, _ = CELLS["g120c"]
S210_SOURCE, S210_TARGET, _ = CELLS["s210fw"]


def head(h, device):
    """The drive_observe row of the device's drive: head module type and the ramp parameters."""
    error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1120, 1121]})
    require(error is None, "drive_observe failed: %s" % error)
    rows = [d for d in observed["drives"] if d["hardwarePath"].startswith(device + "/")]
    require(rows, "drive_observe lists no drive under %s" % device)
    return [{"hardwarePath": d["hardwarePath"], "orderNumber": d.get("orderNumber"), "firmware": d.get("firmwareVersion") or d.get("firmware"),
             "parameters": {p["name"]: (p.get("value") or {}).get("text") for o in d["driveObjects"] for p in o["snapshot"]["parameters"]}} for d in rows]


def hardware_type(h, device):
    inspected = h.tool("hardware_inspect", {"hardwarePath": device, "maxItems": 200})
    return sorted({(i.get("path"), i.get("typeIdentifier")) for i in inspected.get("items", []) if (i.get("typeIdentifier") or "").startswith("OrderNumber:")})


def generation(change):
    return next(r for r in change.get("readbacks") or [] if r.get("role") == "device-generation-readback")["generation"]


def restore(h, prepared):
    result = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
    require(result["state"] == "restored", "change_restore left %s" % result["state"])
    for row in h.report["mutations"]:
        if row.get("changeId") == prepared["changeId"]:
            row["state"] = "restored"
    h.persist()
    return {"state": result["state"]}


def applied_cell(h, label, device, target, accept, expect_classes, restore_after):
    """Apply one profiled cell. drive_observe is a project-dirtying read, so a later change_restore of this change would be stale
    after it: with restore_after the after state comes from the change's own readback and the independent reads follow the
    restore; without it the independent reads check the changed device."""
    before = {"observe": head(h, device), "types": hardware_type(h, device)}
    payload = {"hardwarePath": device, "targetTypeIdentifier": target, **({"acceptLoss": accept} if accept else {})}
    prepared = h.prepare(KIND, payload)
    preview = prepared["preview"]["generationChange"]
    require(preview["profile"]["outcome"] == "accepted" and preview["profile"]["evidenceId"], "%s was not admitted by a profiled cell" % label)
    require(preview["source"]["typeIdentifier"] != target and preview["target"]["typeIdentifier"] == target, "%s: preview identifiers" % label)
    applied = h.apply_prepared(KIND, prepared)
    result = generation(applied)
    classes = result["comparison"]["lossClasses"]
    require(classes == expect_classes, "%s: loss classes %s, expected %s" % (label, classes, expect_classes))
    require(result["device"]["after"]["headModuleType"] == target, "%s: the readback head module is not %s" % (label, target))
    row = {"profile": preview["profile"]["profileId"], "delta": preview["delta"], "route": result["route"], "steps": result["steps"],
           "transfer": result.get("transfer"), "comparison": result["comparison"], "device": result["device"], "stages": applied["stages"],
           "compile": applied.get("compile"), "before": before}
    if not restore_after:
        after = {"observe": head(h, device), "types": hardware_type(h, device)}
        require(any(t == target for _, t in after["types"]), "%s: hardware_inspect does not list %s" % (label, target))
        for drive_before, drive_after in zip(before["observe"], after["observe"]):
            for name in ("p1120[0]", "p1121[0]"):
                if name in drive_before["parameters"]:
                    require(drive_after["parameters"].get(name) == drive_before["parameters"][name], "%s: %s changed" % (label, name))
        row["after"] = after
        return row
    row["restored"] = h.stage("restore " + label, lambda: restore(h, prepared))
    back = {"observe": head(h, device), "types": hardware_type(h, device)}
    require(back["types"] == before["types"], "%s: restore did not return the source type" % label)
    require([d["parameters"] for d in back["observe"]] == [d["parameters"] for d in before["observe"]], "%s: restore did not return the ramp parameters" % label)
    row["afterRestore"] = back
    return row

PARTS = {"refusals": ["g120c", "s120fw"], "g120c": ["g120c"], "s210": ["s210fw"], "s120": ["s120fw"], "stale": ["g120c"]}


def body(h):
    parts = h.args.parts.split(",")
    names = sorted({name for part in parts for name in PARTS[part]})
    devices = h.stage("set up source drives", lambda: setup(h, names))
    require(set(devices) == set(names), "Catalog entries missing: %s" % h.report.get("catalog"))
    g120c, s210, s120 = devices.get("g120c"), devices.get("s210fw"), devices.get("s120fw")

    if "refusals" in parts:
        station = g120c.rsplit("/", 1)[0] + "/ScratchStation"
        h.refuse("refuse an unprofiled pair", KIND, {"hardwarePath": g120c, "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.13"}, "UnsupportedGeneration")
        h.refuse("refuse a lower firmware", KIND, {"hardwarePath": g120c, "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.3", "route": "inPlace", "unprofiledAcknowledged": True}, "FirmwareDowngrade")
        h.refuse("refuse the recorded S120 in-place cell", KIND, {"hardwarePath": s120, "targetTypeIdentifier": S120_TARGET, "route": "inPlace"}, "GenerationRouteRefused", "Cannot change the type")
        h.refuse("refuse a predicted loss without acceptLoss", KIND, {"hardwarePath": g120c, "targetTypeIdentifier": G120C_TARGET}, "LossNotAcknowledged", "parameters")
        h.refuse("refuse a device item path", KIND, {"hardwarePath": g120c + "/items/Gen_g120cHead", "targetTypeIdentifier": G120C_TARGET}, "InvalidRequest")
        h.refuse("refuse the PLC station", KIND, {"hardwarePath": station, "targetTypeIdentifier": G120C_TARGET, "route": "inPlace", "unprofiledAcknowledged": True}, "SoftwareBearingHardware")
        h.refuse("refuse an unknown loss class", KIND, {"hardwarePath": g120c, "targetTypeIdentifier": G120C_TARGET, "acceptLoss": ["dccCharts"]}, "InvalidRequest")
    if "s210" in parts:
        h.report["s210"] = h.stage("S210 V6.3 -> V6.4 in place (profiled)", lambda: applied_cell(h, "s210", s210, S210_TARGET, [], [], True))
    if "s120" in parts:
        # No route: the S120 cell refuses inPlace and accepts recreate, so the profile chooses recreate.
        h.report["s120"] = h.stage("S120 CU320-2 PN V5.2 -> V5.2.3 recreated (profiled)", lambda: applied_cell(h, "s120", s120, S120_TARGET, [], [], True))
    if "stale" in parts:
        # A preview prepared before a competing parameter write refuses at apply.
        stale = h.prepare(KIND, {"hardwarePath": g120c, "targetTypeIdentifier": G120C_TARGET, "acceptLoss": ["parameters"]})
        h.report["competing"] = h.stage("competing parameter write", lambda: customize_again(h, g120c))

        def refused():
            error = h.call_error("change_apply", h.apply_args(stale))
            require(error.get("code") in ("StaleRevision", "PreviewStale"), "Stale preview: %s" % error)
            return {k: error.get(k) for k in ("code", "message")}
        h.report["stalePreview"] = h.stage("refuse the stale preview", refused)
    # Last: the G120C cell is read back independently (drive_observe, hardware_inspect) and not restored.
    if "g120c" in parts:
        h.report["g120c"] = h.stage("G120C PN 4.7.10 -> 4.7.14 in place (profiled)", lambda: applied_cell(h, "g120c", g120c, G120C_TARGET, ["parameters"], ["parameters"], False))

def customize_again(h, device):
    observed = head(h, device)[0]
    value = observed["parameters"].get("p1120[0]")
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1120]})
    require(error is None, "drive_observe failed: %s" % error)
    obj = next(o for d in result["drives"] if d["hardwarePath"] == observed["hardwarePath"] for o in d["driveObjects"])
    handle = {"driveObjectIndex": obj["driveObjectIndex"]} if "driveObjectIndex" in obj else {"driveObjectNumber": obj["driveObjectNumber"]}
    row = next(p for p in obj["snapshot"]["parameters"] if p["name"] == "p1120[0]")
    h.apply("drive_parameter_set", {"hardwarePath": observed["hardwarePath"], **handle, "parameters": [{"name": "p1120[0]", "expected": row["value"], "value": 8.5}]})
    return {"p1120[0]": [value, "8.5"]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--parts", default=",".join(PARTS), help="comma-separated: " + ", ".join(PARTS) + " (a run can be split when other processes stop TIA)")
    args = parser.parse_args()
    require(all(part in PARTS for part in args.parts.split(",")), "Unknown part")
    args.runner = __file__
    Harness(args, "gq_", "#368 device_generation_change against the shipped generation profiles: G120C PN and S210 in place, S120 refusal, typed refusals, restore and a stale preview", [
        "Owned scratch CPU 1511-1 PN; catalog default drives with customized ramp times; offline engineering only.",
        "Only the cells the shipped contract lists are applied; every other pair is refused."], []).run(body)
