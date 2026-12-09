"""Spike for #368: does an in-place DeviceItem.ChangeType on a drive's head module (route A) change its firmware or generation
while keeping its configuration? Natively, in one owned scratch CPU 1511-1 PN.

Per requested cell, a source drive is added from an exact catalog identifier, joined to a subnet with an explicit IPv4 address
(the G120C PN also to the CPU's IO system), and the project compiled. Then device_generation_change runs with route inPlace,
unprofiledAcknowledged and every loss class accepted, so a write that Startdrive performs is never failed by the comparison: the
readback (generation.comparison) records exactly what survived (device items, addresses, network identity, port partners,
drive objects, telegrams, parameters, BICO). A native refusal of ChangeType is recorded as it is. Every attempt is restored from
its checkpoint with change_restore before the next cell. With --route recreate the same cells run route B instead.

The cells come from catalog identifiers recorded on this workstation (C:/lq/373 family probe); --cells selects some of them,
so a run can be split when other processes stop TIA.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change
from qualify_device_copy import interface
from qualify_drives import outcome

KIND = "device_generation_change"
SUBNET = "GenNet"
IO_SYSTEM = "GenIoSystem"
LOSSES = ["deviceItems", "driveObjects", "parameters", "bico", "telegrams", "addresses", "network", "ports", "safetyDestination"]
# name: (source identifier, target identifier, join the CPU's IO system)
CELLS = {
    "g120c": ("OrderNumber:6SL3210-1KE11-8UF2/4.7.10", "OrderNumber:6SL3210-1KE11-8UF2/4.7.14", True),
    "s120fw": ("OrderNumber:6SL3040-1MA01-0Axx/V5.2/S120", "OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120", False),
    "s210new": ("OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210", "OrderNumber:6SL5310-1BB10-1xFx/V6.4/S210", False),
    "s210fw": ("OrderNumber:6SL5310-1BE17-0xFx/V6.3/S210", "OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210", False),
    "s120s220": ("OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120", "OrderNumber:6SL5140-3MA00-0Axx/V6.6/S220", False),
    "g220fw": ("OrderNumber:6SL41xx-2xxxx-xxBx/V6.4/G220", "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220", False),
}


def catalog_has(h, identifier):
    order = identifier.split(":", 1)[1].split("/", 1)[0]
    rows = h.tool("hardware_catalog_search", {"filter": order, "maxItems": 400})["entries"]
    return any(r.get("typeIdentifier") == identifier for r in rows)


def setup(h, names):
    plc = h.owned_scratch("generation spike")
    h.watch_owned_tia()
    root = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]
    controller = interface(h, root + "ScratchStation")
    change(h, "network_configure", {"hardwarePath": controller["path"], "nodeName": controller["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                    "attributes": {"Address": "192.0.2.10", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    controller = interface(h, root + "ScratchStation")
    devices = {}
    for n, name in enumerate(names):
        source, target, io = CELLS[name]
        availability = {"source": catalog_has(h, source), "target": catalog_has(h, target)}
        h.report.setdefault("catalog", {})[name] = availability
        if not all(availability.values()):
            continue
        device = "Gen_" + name
        change(h, "hardware_add", {"typeIdentifier": source, "deviceName": device, "itemName": device + "Head"}, {}, compile=False)
        port = interface(h, root + device)
        change(h, "network_configure", {"hardwarePath": port["path"], "nodeName": port["network"]["nodes"][0]["name"], "subnetName": SUBNET,
                                        "attributes": {"Address": "192.0.2.%d" % (20 + n), "SubnetMask": "255.255.255.0"}}, {}, compile=False)
        if io:
            port = interface(h, root + device)
            payload = {"hardwarePath": port["path"], "connectorIndex": 0, "controllerHardwarePath": controller["path"], "controllerIndex": 0}
            if not h.report.get("ioSystemCreated"):
                payload["createIoSystemName"] = IO_SYSTEM
                h.report["ioSystemCreated"] = True
            else:
                payload["ioSystemName"] = IO_SYSTEM
            change(h, "network_io_assign", payload, {"plcPath": plc})
        devices[name] = root + device
    h.apply("project_compile", {})
    for name, device in devices.items():
        h.report.setdefault("customized", {})[name] = h.stage("customize " + name, lambda: customize(h, device))
    return devices


def customize(h, device):
    """Ramp-up and ramp-down times (p1120, p1121) of every drive object that lists them, set away from their defaults, so the
    comparison shows whether a user value survives."""
    error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1120, 1121]})
    require(error is None, "drive_observe failed: %s" % error)
    written = []
    for drive in observed["drives"]:
        if not drive["hardwarePath"].startswith(device + "/"):
            continue
        for obj in drive["driveObjects"]:
            scalars = [p for p in obj["snapshot"]["parameters"] if (p.get("value") or {}).get("kind") == "scalar"]
            # An array's header row (arrayIndex -1 beside indexed rows) is refused by third-generation drives; write the elements.
            indexed = {p["number"] for p in scalars if p.get("arrayIndex", -1) >= 0}
            rows = [p for p in scalars if p.get("arrayIndex", -1) >= 0 or p["number"] not in indexed][:4]
            if not rows:
                continue
            handle = {k: obj[k] for k in ("driveObjectNumber", "driveObjectIndex") if obj.get(k) is not None}
            handle = {"driveObjectIndex": handle["driveObjectIndex"]} if "driveObjectIndex" in handle else {"driveObjectNumber": handle["driveObjectNumber"]}
            parameters = [{"name": p["name"], "expected": p["value"], "value": 7.5 if p["number"] == 1120 else 4.5} for p in rows]
            h.apply("drive_parameter_set", {"hardwarePath": drive["hardwarePath"], **handle, "parameters": parameters})
            written.append({"hardwarePath": drive["hardwarePath"], **handle, "parameters": [p["name"] for p in parameters]})
    return written


def attempt(h, name, device, route):
    source, target, _ = CELLS[name]
    payload = {"hardwarePath": device, "targetTypeIdentifier": target, "route": route, "unprofiledAcknowledged": True, "acceptLoss": LOSSES}
    row = {"cell": name, "route": route, "source": source, "target": target, "devicePath": device}
    error, prepared = outcome(h, "change_prepare", {"kind": KIND, "payload": payload, "includeDetails": True})
    if error:
        row.update(prepared=False, prepareError=error)
        return row
    preview = prepared["preview"]["generationChange"]
    row["preview"] = {k: preview.get(k) for k in ("step", "route", "profile", "dcc", "delta")}
    row["previewCaptured"] = {k: v for k, v in preview["captured"].items() if k not in ("telegrams",)}
    dispatch = {"kind": KIND, "changeId": prepared["changeId"], "previewHash": prepared["previewHash"], "state": "dispatching"}
    h.report["mutations"].append(dispatch)
    result = h.client.request("tools/call", {"name": "change_apply", "arguments": {**h.apply_args(prepared), "includeDetails": True}})
    content = result.get("structuredContent") or {}
    status = h.tool("change_status", {"changeId": prepared["changeId"]})
    readback = next((r for r in status.get("readbacks") or [] if r.get("role") == "device-generation-readback"), None)
    row.update(applied=not result.get("isError"), applyError=content.get("error") if result.get("isError") else None, state=status["state"],
               stages=status.get("stages"), compile=status.get("compile"), generation=(readback or {}).get("generation"))
    dispatch["state"] = status["state"]
    if status["state"] in ("applied", "recovery_required"):
        restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
        row["restore"] = restored["state"]
        dispatch["state"] = "restored" if restored["state"] == "restored" else restored["state"]
        require(restored["state"] == "restored", "change_restore left %s" % restored["state"])
    return row


def body(h):
    names = h.args.cells.split(",")
    devices = h.stage("set up source drives", lambda: setup(h, names))
    results = h.report.setdefault("cells", [])
    for name in names:
        if name not in devices:
            results.append({"cell": name, "skipped": "catalog entry missing", "catalog": h.report["catalog"].get(name)})
            continue
        if h.args.route != "auto":
            results.append(h.stage("%s %s" % (h.args.route, name), lambda: attempt(h, name, devices[name], h.args.route)))
            h.persist()
            continue
        # auto: inPlace first; when ChangeType refuses, recreate on the same device after the checkpoint restore.
        first = h.stage("inPlace " + name, lambda: attempt(h, name, devices[name], "inPlace"))
        results.append(first)
        h.persist()
        if (first.get("applyError") or {}).get("code") == "GenerationRouteRefused":
            results.append(h.stage("recreate " + name, lambda: attempt(h, name, devices[name], "recreate")))
            h.persist()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    parser.add_argument("--cells", default=",".join(CELLS))
    parser.add_argument("--route", choices=("inPlace", "recreate", "auto"), default="inPlace")
    args = parser.parse_args()
    unknown = [c for c in args.cells.split(",") if c not in CELLS]
    require(not unknown, "Unknown cells: %s" % unknown)
    args.runner = __file__
    Harness(args, "gs_", "#368 spike: device_generation_change route %s per cell in one owned scratch CPU 1511-1 PN" % args.route, [
        "Unprofiled cells with unprofiledAcknowledged and every loss class accepted: the run records what the route keeps, it does not admit cells.",
        "One drive per cell, a fresh catalog default configuration (no motor, no custom parameters); the G120C PN is an IO device of the CPU.",
        "Offline engineering only; every attempt is restored from its checkpoint."], []).run(body)
