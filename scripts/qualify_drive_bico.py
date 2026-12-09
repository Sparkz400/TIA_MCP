"""Qualify drive_parameter_connect (BICO write and reconnect) natively in one owned scratch CPU 1511-1 PN.

Two SINAMICS G120C PN (the newest installed catalog entry with a /<firmware> suffix) and one SINAMICS G220 (the newest
"G220" entry whose type identifier carries /V<firmware>/G220) are added and compiled with save. drive_observe lists their
drive objects. Then, each with preview, checkpoint, apply, readback by reference identity, change_status and drive_observe:

- same drive object: DriveA p1055[0] (jog 1) connected to DriveA r722.3 (digital input 3), restored from its checkpoint;
- a batch: a constant (p2103[0] = 1), a disconnect (p2104[0], connected to r722.2) and a second same-object connect, on
  DriveA, restored from its checkpoint;
- another drive object: a binector input of one G220 drive object connected to a bit of r722 on another drive object of
  the same G220 (where the G220 has two), restored; the native answer is recorded either way;
- another device: DriveB p1055[0] connected to DriveA r722.3; the native answer (applied, or refused at apply and restored)
  is recorded.

Typed refusals change nothing: a protected (telegram selection) target, a Safety Integrated source, a display parameter
target, a source that is no parameter name, an unknown parameter, an unknown bit, a disconnect without interconnection,
the other drive object handle, and a stale preview (StaleRevision at apply after another change).
"""
from __future__ import annotations

import argparse
import re
from pathlib import Path

from library_native_harness import Harness, require
from qualify_drives import handle, other_handle, outcome

LIMITATIONS = [
    "Two SINAMICS G120C PN and one SINAMICS G220 added to an owned scratch CPU 1511-1 PN, not connected to the CPU's IO system "
    "and never commissioned; BICO rows are chosen from the drives' factory interconnections, not from an application.",
    "Readback compares the reference identity (hardware path, driveId, parameter name, number, array index, bit) the worker "
    "resolves; Startdrive's own UI is not compared.",
    "Startdrive may recalculate dependent parameters; side effects are recorded, no dependency graph is modeled.",
    "Offline engineering values only; no online values, upload, download or RAM-to-ROM.",
]
DRIVES = ("DriveA", "DriveB", "DriveG220")


def add(h, name, identifier):
    prepared = h.prepare("hardware_add", {"typeIdentifier": identifier, "deviceName": name, "itemName": name + "Item"})
    applied = h.stage("apply hardware_add " + name, lambda: h.tool("change_apply", {**h.apply_args(prepared), "compile": False, "save": False}))
    require(applied["state"] == "applied", "%s was not added" % name)


def catalog(h):
    entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
    g120 = sorted((e for e in entries if " PN" in (e.get("typeName") or "") and "/" in e["typeIdentifier"]),
                  key=lambda e: [int(x) for x in e["typeIdentifier"].rsplit("/", 1)[1].split(".") if x.isdigit()])
    require(g120, "No SINAMICS G120C PN with a firmware suffix in the installed catalog")
    rows = [e for e in h.tool("hardware_catalog_search", {"filter": "G220", "maxItems": 200})["entries"]
            if e.get("typeName") == "G220" and re.search(r"/V\d+(\.\d+)*/G220$", e.get("typeIdentifier", ""))]
    g220 = sorted(rows, key=lambda e: ([int(x) for x in re.search(r"/V([\d.]+)/G220$", e["typeIdentifier"]).group(1).split(".")], e["typeIdentifier"]))
    h.report["catalog"] = {"g120c": g120[-1], "g220": g220[-1] if g220 else None}
    return g120[-1]["typeIdentifier"], g220[-1]["typeIdentifier"] if g220 else None


def listing(h):
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [107], "includeComponents": False})
    require(error is None, "drive_observe failed: %s" % error)
    rows = {}
    for drive in result["drives"]:
        device = next((d for d in DRIVES if "/devices/%s/" % d in drive["hardwarePath"] + "/"), None)
        for obj in drive["driveObjects"]:
            rows.setdefault(device, []).append({"hardwarePath": drive["hardwarePath"], **handle(obj)})
    return rows


def observe(h, ref, numbers):
    """name -> drive_observe value object for the listed numbers of one drive object."""
    error, result = outcome(h, "drive_observe", {"maxItems": 2000, "hardwarePath": ref["hardwarePath"], "parameterNumbers": numbers, "includeComponents": False})
    require(error is None, "drive_observe failed: %s" % error)
    objects = [o for d in result["drives"] for o in d["driveObjects"] if handle(o) == {k: v for k, v in ref.items() if k != "hardwarePath"}]
    require(len(objects) == 1, "Drive object %s is not listed once" % ref)
    return {p["name"]: p["value"] for p in objects[0]["snapshot"]["parameters"]}


def point(ref, name):
    return {**ref, "name": name}


def connect_payload(rows):
    return {"items": [{"target": t, "source": s} for t, s in rows]} if len(rows) > 1 else {"target": rows[0][0], "source": rows[0][1]}


def apply_and_check(h, label, payload, watch):
    """Prepare, apply with checkpoint, check the readback role and drive_observe, restore from the checkpoint and check the
    original values again. watch: [(ref, number, name, expected after: ('reference', source name) or ('scalar', text))]."""
    before = h.stage("read before " + label, lambda: [observe(h, ref, [number]).get(name) for ref, number, name, _ in watch])
    prepared = h.prepare("drive_parameter_connect", payload)
    rows = prepared["preview"]["parameterConnections"]["rows"]
    applied = h.apply_prepared("drive_parameter_connect", prepared)
    receipt = h.stage(label + ": device compile lists the drives as not compiled", lambda: not_compiled(applied))
    readback = next(r for r in applied["readbacks"] if r["role"] == "drive-parameter-connect-readback")["connections"]["readback"]
    side = next(r for r in applied["readbacks"] if r["role"] == "drive-parameter-connect-side-effects")
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    require(status["state"] == "applied", "change_status: %s" % status["state"])

    def observed():
        values = []
        for ref, number, name, (kind, expected) in watch:
            value = observe(h, ref, [number]).get(name)
            require(value and value["kind"] == kind and (value.get("parameterName") if kind == "reference" else value.get("text")) == expected,
                    "drive_observe shows %s = %s, expected %s %s" % (name, value, kind, expected))
            values.append(value)
        return values
    after = h.stage(label + ": drive_observe reports the new values", observed)

    def restore():
        result = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
        require(result["state"] == "restored", "restore: %s" % result["stages"])
        back = [observe(h, ref, [number]).get(name) for ref, number, name, _ in watch]
        require(back == before, "The restored values %s differ from %s" % (back, before))
        return {"state": result["state"], "stages": result["stages"], "values": back}
    restored = h.stage(label + ": restore from the checkpoint", restore)
    return {"preview": rows, "readback": readback, "sideEffects": side, "compile": receipt, "status": status["state"],
            "before": before, "observedAfter": after, "restore": restored}


def not_compiled(applied):
    receipt = applied["compile"]
    skipped = sorted(x["target"] for x in receipt.get("notCompiled") or [])
    require(skipped and all(name in DRIVES for name in skipped), "Expected only drives under notCompiled: %s" % skipped)
    return {"notCompiled": skipped, "targets": [t["targetPath"] for t in receipt["targets"]]}


def recorded(h, label, payload):
    """A change whose native outcome is not known beforehand: applied and restored, or refused at prepare or at apply
    (restored from its checkpoint). Untyped failures still fail the run."""
    def run():
        result = h.client.request("tools/call", {"name": "change_prepare", "arguments": {"kind": "drive_parameter_connect", "payload": payload, "includeDetails": True}})
        if result.get("isError"):
            return {"outcome": "refusedAtPrepare", "error": (result.get("structuredContent") or {}).get("error")}
        prepared = result["structuredContent"]
        applied = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
        content = applied.get("structuredContent") or {}
        if applied.get("isError"):
            restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
            return {"outcome": "refusedAtApply", "preview": prepared["preview"]["parameterConnections"]["rows"], "error": content.get("error"),
                    "restored": restored["state"]}
        readback = next(r for r in content["readbacks"] if r["role"] == "drive-parameter-connect-readback")["connections"]["readback"]
        restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
        require(restored["state"] == "restored", "restore: %s" % restored["stages"])
        return {"outcome": "applied", "preview": prepared["preview"]["parameterConnections"]["rows"], "readback": readback, "restored": restored["state"]}
    return h.stage(label, run)


def cross_object(h, objects):
    """A G220 pair (target drive object with a referenced p1055[0] or p2103[0], source object with r722) or None."""
    candidates = []
    for ref in objects:
        values = observe(h, ref, [722, 1055, 2103])
        candidates.append((ref, values))
    sources = [ref for ref, values in candidates if "r722" in values]
    targets = [(ref, name) for ref, values in candidates for name in ("p1055[0]", "p2103[0]") if name in values and values[name]["kind"] in ("reference", "scalar")]
    for target, name in targets:
        for source in sources:
            if source != target:
                return target, name, source, {str(ref): sorted(values) for ref, values in candidates}
    return None, None, None, {str(ref): sorted(values) for ref, values in candidates}


def body(h):
    h.owned_scratch("drive bico")
    h.watch_owned_tia()
    g120, g220 = catalog(h)
    add(h, "DriveA", g120)
    add(h, "DriveB", g120)
    boundaries = h.report["boundaries"] = {}
    if g220:
        error, _ = outcome(h, "change_prepare", {"kind": "hardware_add", "payload": {"typeIdentifier": g220, "deviceName": "DriveG220", "itemName": "DriveG220Item"}})
        if error:
            boundaries["g220Add"] = error
        else:
            add(h, "DriveG220", g220)
    h.apply("project_compile", {})
    objects = h.report["driveObjects"] = h.stage("list the drive objects", lambda: listing(h))
    require(len(objects.get("DriveA", [])) == 1 and len(objects.get("DriveB", [])) == 1, "Expected one drive object per G120C: %s" % objects)
    a, b = objects["DriveA"][0], objects["DriveB"][0]
    kind = "drive_parameter_connect"

    # Refusals first: nothing changes.
    numbers = [922, 1055, 1056, 2103, 2104, 722]
    start = h.stage("read DriveA before the refusals", lambda: observe(h, a, numbers))
    start_b = h.stage("read DriveB", lambda: observe(h, b, [1055]))
    h.report["driveA"] = {name: start.get(name) for name in ("p922", "p1055[0]", "p1055[1]", "p2103[0]", "p2104[0]")}
    require(start.get("p1055[1]", {}).get("parameterName") == "r722.0" and start.get("p2104[0]", {}).get("kind") == "reference",
            "The G120C factory interconnections differ from the expected ones: %s" % h.report["driveA"])
    safety = sorted(n for n in observe(h, a, list(range(9700, 9800))) if n.startswith("r"))
    h.refuse("refuse a protected target (telegram selection p922)", kind, {"target": point(a, "p922"), "source": {"constant": 1}}, "SafetyBoundary")
    # The number decides, before resolution: a listed Safety Integrated display parameter if DriveA has one, else r9722.0.
    h.report["safetySourceListed"] = safety
    h.refuse("refuse a Safety Integrated source", kind, {"target": point(a, "p1055[0]"), "source": point(a, safety[0] if safety else "r9722.0")}, "SafetyBoundary")
    h.refuse("refuse a display parameter target", kind, {"target": point(a, "r722"), "source": {"constant": 1}}, "ReadOnlyParameter")
    h.refuse("refuse a source that is no parameter name", kind, {"target": point(a, "p1055[0]"), "source": point(a, "DI3")}, "InvalidRequest")
    h.refuse("refuse an unknown source parameter", kind, {"target": point(a, "p1055[0]"), "source": point(a, "r29999")}, "ParameterNotFound")
    h.refuse("refuse an unknown bit", kind, {"target": point(a, "p1055[0]"), "source": point(a, "r2090.30")}, "ParameterNotFound")
    h.refuse("refuse a disconnect without interconnection", kind, {"target": point(a, "p1055[0]"), "source": {"disconnect": True}}, "InvalidRequest")
    other = {"hardwarePath": a["hardwarePath"], **other_handle(a)}
    h.refuse("refuse the other drive object handle", kind, {"target": point(other, "p1055[0]"), "source": {"constant": 1}}, "DriveObjectHandleMismatch")
    h.refuse("refuse a batch with one bad row before any write", kind, connect_payload([(point(a, "p1055[0]"), point(a, "r722.3")), (point(a, "p922"), {"constant": 1})]), "SafetyBoundary")
    unchanged = h.stage("DriveA unchanged by the refusals", lambda: observe(h, a, numbers))
    require(unchanged == start, "A refusal changed DriveA")

    # Same drive object, single row.
    h.report["sameObject"] = apply_and_check(h, "same drive object", connect_payload([(point(a, "p1055[0]"), point(a, "r722.3"))]),
                                             [(a, 1055, "p1055[0]", ("reference", "r722.3"))])
    # Batch: constant, disconnect and connect.
    h.report["batch"] = apply_and_check(h, "batch of constant, disconnect and connect", connect_payload([
        (point(a, "p2103[0]"), {"constant": 1}), (point(a, "p2104[0]"), {"disconnect": True}), (point(a, "p1056[0]"), point(a, "r722.4"))]),
        [(a, 2103, "p2103[0]", ("scalar", "1")), (a, 2104, "p2104[0]", ("scalar", "0")), (a, 1056, "p1056[0]", ("reference", "r722.4"))])

    # Stale preview: prepared, then another change applied, then refused at apply.
    stale = h.prepare(kind, connect_payload([(point(a, "p1055[0]"), point(a, "r722.5"))]))
    other_change = h.prepare(kind, connect_payload([(point(a, "p1055[0]"), point(a, "r722.4"))]))
    h.apply_prepared(kind, other_change)

    def refuse_stale():
        error = h.call_error("change_apply", h.apply_args(stale))
        require(error.get("code") == "StaleRevision", "Expected StaleRevision, observed %s: %s" % (error.get("code"), error.get("message")))
        status = h.tool("change_status", {"changeId": stale["changeId"]})
        require(status["state"] == "prepared" and not status["stages"], "The stale change left state %s" % status["state"])
        require(observe(h, a, [1055]).get("p1055[0]", {}).get("parameterName") == "r722.4", "The stale apply changed p1055[0]")
        return error
    h.report["stale"] = h.stage("refuse a stale preview", refuse_stale)
    h.stage("restore the change that made the preview stale", lambda: h.tool("change_restore", {"changeId": other_change["changeId"], "previewHash": other_change["previewHash"]})["state"])

    # Another drive object of one device, where the fixture has one: every catalog drive this runner can add brings one
    # drive object, and Startdrive V21 cannot add more (G-005), so the row is recorded as a fixture boundary otherwise.
    g220_objects = objects.get("DriveG220", [])
    h.report["g220Objects"] = g220_objects
    if len(g220_objects) >= 2:
        target, name, source, seen = h.stage("choose a G220 cross-object pair", lambda: cross_object(h, g220_objects))
        h.report["g220Parameters"] = seen
        if target:
            h.report["crossObject"] = recorded(h, "another drive object of the G220", connect_payload([(point(target, name), point(source, "r722.0"))]))
        else:
            boundaries["crossObject"] = "No G220 drive object pair with a binector input (p1055[0], p2103[0]) and r722 on different objects."
    else:
        boundaries["crossObject"] = ("Each drive of this fixture lists one drive object (G120C PN: 1, G220: %d); Startdrive V21 cannot add a drive object (G-005), "
                                     "so no cross-object row exists on an owned fixture." % len(g220_objects))
    if len(g220_objects) == 1:
        g = g220_objects[0]
        values = h.stage("read the G220 binector inputs", lambda: observe(h, g, [722, 1055, 2103]))
        h.report["g220Values"] = {k: values[k] for k in ("c1055[0]", "c1055[1]", "c2103[0]", "c2103[1]") if k in values}
        if "c1055[0]" in values and "r722" in values:
            # The G220 names its command data set parameters cXXXX; its drive object number is readable, so drive_observe
            # names the owner of a reference (DO<n>).
            h.report["g220SameObject"] = apply_and_check(h, "G220 same drive object (c1055[0] from r722.3, c2103[0] disconnected)", connect_payload([
                (point(g, "c1055[0]"), point(g, "r722.3")), (point(g, "c2103[0]"), {"disconnect": True})]),
                [(g, 1055, "c1055[0]", ("reference", "r722.3")), (g, 2103, "c2103[0]", ("scalar", "0"))])
            owner = h.report["g220SameObject"]["observedAfter"][0].get("driveId")
            require(owner == "DO%d" % g["driveObjectNumber"], "drive_observe names the owner %s" % owner)
            h.report["crossFamily"] = h.refuse("refuse a source on another device of another family (G220 c1055[0] from G120C DriveA r722.3)", kind,
                                               connect_payload([(point(g, "c1055[0]"), point(a, "r722.3"))]), "InvalidRequest", "another device")
        else:
            boundaries["g220"] = "The G220 drive object lists no c1055[0] or r722: %s" % sorted(values)

    # Another device.
    # Another device: Startdrive's setter refuses it ("should be under the same device", run bc_d2316652 of 9 December 2026),
    # so prepare refuses it before any write.
    h.report["crossDevice"] = h.refuse("refuse a source on another device (DriveB p1055[0] from DriveA r722.3)", kind,
                                       connect_payload([(point(b, "p1055[0]"), point(a, "r722.3"))]), "InvalidRequest", "another device")
    final = h.stage("DriveA and DriveB after every restore", lambda: {"DriveA": observe(h, a, numbers), "DriveB": observe(h, b, [1055])})
    h.report["final"] = final
    require(final["DriveA"] == start and final["DriveB"] == start_b, "A drive was not restored to its starting values")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "bc_", "D10 drive_parameter_connect on two SINAMICS G120C PN and one G220 in one owned scratch CPU 1511-1 PN", LIMITATIONS, []).run(body)
