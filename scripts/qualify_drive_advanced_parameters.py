"""Qualify the explicitly non-public AdvancedParameters fallback (#369) natively, in one owned scratch CPU 1511-1 PN.

Two Hosts on the same owned scratch project, gate off first, then gate on:

1. Host WITHOUT --enable-non-public-composition: the owned scratch gets a G120C PN, an S120 CU320-2 PN and an S210 (exact
   catalog identifiers with a firmware suffix, recorded in the report) and is saved. drive_advanced_parameters_probe is not
   listed; tia_capabilities reports the capability disabled; an ordinary drive_observe carries no advancedParameters; a
   drive_observe asking for the fallback (names, the per-call flag, or both) is refused with NonPublicCompositionDisabled.
2. Host WITH --enable-non-public-composition, same project reopened in a fresh owned instance: tia_capabilities reports
   notProbed; drive_advanced_parameters_probe reports per drive object available/absent/error and whether p307[0] and p972 are
   found; drive_observe reads p307[0] and p972 through the fallback per drive (exact names, values, provenance), next to
   what the public Parameters/ReadParameters show for 307 and 972; the gate-on refusals (no per-call flag, no hardwarePath, a
   Safety Integrated name) are typed; tia_capabilities then reports the last probe. Per family, object_service_probe lists the
   first drive object's compositions through the documented GetCompositionInfos (read-only), as a public cross-check. Nothing is written: the reads are compared
   before and after and the project is never saved in this Host.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change
from qualify_drives import outcome
from spike_device_generation import catalog_has

OPTION = "--enable-non-public-composition"
NAMES = ["p307[0]", "p972"]
# name: catalog identifier with a firmware suffix (docs/verification/device-generation-20261209.md, drive-replace-from-reference-20261209.md)
DRIVES = {
    "g120c": "OrderNumber:6SL3210-1KE21-3AF1/4.7.14",
    "s120": "OrderNumber:6SL3040-1MA01-0Axx/V5.2.3/S120",
    "s210": "OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210",
}


def capability(h):
    rows = [r for r in h.tool("tia_capabilities")["capabilities"] if r["name"] == "nonPublicComposition.advancedParameters"]
    require(len(rows) == 1, "tia_capabilities lists no nonPublicComposition.advancedParameters row")
    return rows[0]


def drives_of(h, devices):
    """Every drive item (hardwarePath) per added device, from an ordinary drive_observe."""
    error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [307, 972]})
    require(error is None, "drive_observe failed: %s" % error)
    require("advancedParameters" not in observed, "an ordinary drive_observe reports advancedParameters")
    for drive in observed["drives"]:
        require(all("advancedParameters" not in o for o in drive["driveObjects"]), "an ordinary drive_observe reports advanced rows")
    result = {}
    for name, device in devices.items():
        result[name] = [{"hardwarePath": d["hardwarePath"], "driveObjects": [
            {"driveId": o["snapshot"]["identity"]["driveId"],
             "public": {p["name"]: (p.get("value") or {}).get("text") for p in o["snapshot"]["parameters"]},
             "sources": {k: v.get("source") for k, v in (o.get("parameterSources") or {}).items()},
             "missing": o.get("parameterNumbersMissing")} for o in d["driveObjects"]]}
            for d in observed["drives"] if d["hardwarePath"].startswith(device + "/")]
        require(result[name], "drive_observe lists no drive under " + device)
    return result


def gate_off(h):
    plc = h.owned_scratch("non-public composition gate off")
    h.watch_owned_tia()
    root = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]
    devices = {}
    for name, identifier in DRIVES.items():
        available = catalog_has(h, identifier)
        h.report.setdefault("catalog", {})[name] = {"typeIdentifier": identifier, "available": available}
        require(available, "Catalog lacks " + identifier)
        device = "Adv_" + name
        change(h, "hardware_add", {"typeIdentifier": identifier, "deviceName": device, "itemName": device + "Head"}, {}, compile=False)
        devices[name] = root + device
    h.report["compile"] = {k: v for k, v in h.apply("project_compile", {}).items() if k in ("state", "compile")}
    saved = h.stage("save the project", lambda: h.tool("project_save"))
    h.report["projectPath"] = h.tool("tia_session_status")["projects"][0]["path"]
    h.report["devices"] = devices
    h.report["gateOff"] = off = {"plc": plc, "saved": saved}
    listed = [t["name"] for t in h.client.request("tools/list")["tools"]]
    off["probeToolListed"] = "drive_advanced_parameters_probe" in listed
    require(not off["probeToolListed"], "drive_advanced_parameters_probe is listed without " + OPTION)
    off["capability"] = h.stage("capability disabled", lambda: capability(h))
    require(off["capability"]["probe"] == "disabled" and off["capability"]["enabled"] is False, "the capability is not reported disabled")
    off["observe"] = h.stage("ordinary drive_observe without the fallback", lambda: drives_of(h, devices))
    path = off["observe"]["g120c"][0]["hardwarePath"]
    refusals = {}
    for label, extra in (("names and flag", {"advancedParameters": NAMES, "allowNonPublicComposition": True}),
                         ("names only", {"advancedParameters": NAMES}), ("flag only", {"allowNonPublicComposition": True})):
        def refuse(extra=extra):
            error = h.call_error("drive_observe", {"hardwarePath": path, **extra})
            require(error.get("code") == "NonPublicCompositionDisabled" and OPTION in (error.get("message") or ""), "Expected NonPublicCompositionDisabled: %s" % error)
            return {k: error.get(k) for k in ("code", "message")}
        refusals[label] = h.stage("refuse drive_observe with " + label + " without " + OPTION, refuse)
    off["refusals"] = refusals
    return devices


def gate_on(h, devices):
    h.args.host_args = (OPTION,)
    h.stage("restart the Host with " + OPTION, h.connect)
    h.owned_portal("non-public composition gate on")
    h.watch_owned_tia()
    h.report["reopened"] = h.stage("reopen the saved scratch project", lambda: h.reopen_project(h.report["projectPath"]))
    on = h.report["gateOn"] = {}
    listed = [t["name"] for t in h.client.request("tools/list")["tools"]]
    require("drive_advanced_parameters_probe" in listed, "drive_advanced_parameters_probe is not listed with " + OPTION)
    on["capabilityBefore"] = h.stage("capability not probed", lambda: capability(h))
    require(on["capabilityBefore"]["probe"] == "notProbed" and on["capabilityBefore"]["enabled"] is True, "the capability is not reported notProbed")
    before = h.stage("public reads before", lambda: drives_of(h, devices))
    on["probe"] = probe = h.stage("probe every drive object", lambda: h.tool("drive_advanced_parameters_probe", {"parameterNames": NAMES, "maxItems": 2000}))
    rows = [o for d in probe["drives"] for o in d["driveObjects"]]
    require(rows and all(o["provenance"] == "nonPublicComposition" and o["probe"] in ("available", "absent", "error") for o in rows), "probe rows lack provenance or status")
    reads = {}
    for name, drives in before.items():
        for drive in drives:
            path = drive["hardwarePath"]
            arguments = {"hardwarePath": path, "maxItems": 2000, "parameterNumbers": [307, 972], "advancedParameters": NAMES, "allowNonPublicComposition": True}

            def read(arguments=arguments):
                error, observed = outcome(h, "drive_observe", arguments)
                if error is not None:
                    require(error.get("code") == "UnsupportedCapability" and "No other composition name is tried" in (error.get("message") or ""), "unexpected refusal %s" % error)
                    return {"refused": {k: error.get(k) for k in ("code", "message", "details")}}
                objects = []
                for o in observed["driveObjects"] if "driveObjects" in observed else [x for d in observed["drives"] for x in d["driveObjects"]]:
                    block = o["advancedParameters"]
                    require(block["provenance"] == "nonPublicComposition" and block["composition"] == "AdvancedParameters", "advanced block lacks provenance")
                    for row in block["parameters"]:
                        require(row["provenance"] == "nonPublicComposition" and row["source"] == "AdvancedParameters" and row["offlineWriteCandidate"] is False, "advanced row lacks provenance")
                    objects.append({"driveId": o["snapshot"]["identity"]["driveId"], "probe": block["probe"], "reason": block["reason"],
                                    "rows": [{k: row.get(k) for k in ("requestedName", "name", "number", "arrayIndex", "unit", "value", "protectedNumber", "provenance", "source")} for row in block["parameters"]],
                                    "missing": block["missing"], "errors": block["errors"]})
                return {"summary": observed.get("advancedParameters"), "driveObjects": objects}
            reads[path] = h.stage("read %s through the fallback on %s" % (", ".join(NAMES), path), read)
    on["reads"] = reads
    # The outcome is recorded, not assumed: rows where the probe found the composition, a precise refusal where it did not.
    by_path = {d["hardwarePath"]: [o["probe"] for o in d["driveObjects"]] for d in probe["drives"]}
    for path, read in reads.items():
        statuses = by_path.get(path, [])
        if "available" in statuses:
            require("driveObjects" in read and any(o["rows"] for o in read["driveObjects"]), "%s: the probe found the composition but drive_observe read no row" % path)
        else:
            require("refused" in read, "%s: no drive object has the composition, yet drive_observe did not refuse" % path)
    on["valuesRead"] = sum(len(o["rows"]) for read in reads.values() for o in read.get("driveObjects", []))

    # Public cross-check through the documented GetCompositionInfos (object_service_probe, read-only): which composition
    # names each drive object lists, and whether AdvancedParameters is one of them. No name is requested by guess.
    listed = {}
    for name, drives in before.items():
        path = drives[0]["hardwarePath"]

        def compositions(path=path):
            selectors = {"kind": "hardware", "objectPath": h.tool("object_resolve", {"selectors": {"kind": "hardware", "objectPath": path}})["identity"]["objectPath"]}
            error, result = outcome(h, "object_service_probe", {"selectors": selectors, "serviceType": "Siemens.Engineering.MC.Drives.DriveObjectContainer",
                                                                "serviceChildPath": [{"composition": "DriveObjects", "index": 0}], "includeAttributes": False,
                                                                "includeServices": False, "includeInvocations": False, "maxRows": 2000})
            if error is not None:
                return {"hardwarePath": path, "error": {k: error.get(k) for k in ("code", "message")}}
            names = [row["name"] for row in result.get("compositions") or []]
            return {"hardwarePath": path, "nativeType": result.get("nativeType"), "compositions": names, "listsAdvancedParameters": "AdvancedParameters" in names}
        listed[name] = h.stage("list the public compositions of the first drive object of " + name, compositions)
    on["publicCompositions"] = listed
    path = before["g120c"][0]["hardwarePath"]
    refusals = {}
    for label, arguments, code in (
            ("without allowNonPublicComposition", {"hardwarePath": path, "advancedParameters": NAMES}, "InvalidRequest"),
            ("without hardwarePath", {"advancedParameters": NAMES, "allowNonPublicComposition": True}, "InvalidRequest"),
            ("a Safety Integrated name", {"hardwarePath": path, "advancedParameters": ["p307[0]", "p9601"], "allowNonPublicComposition": True}, "SafetyBoundary")):
        def refuse(arguments=arguments, code=code):
            error = h.call_error("drive_observe", arguments)
            require(error.get("code") == code, "Expected %s: %s" % (code, error))
            return {k: error.get(k) for k in ("code", "message")}
        refusals[label] = h.stage("refuse drive_observe " + label, refuse)

    def probe_safety():
        error = h.call_error("drive_advanced_parameters_probe", {"parameterNames": ["p9601"]})
        require(error.get("code") == "SafetyBoundary", "Expected SafetyBoundary: %s" % error)
        return {k: error.get(k) for k in ("code", "message")}
    refusals["probe of a Safety Integrated name"] = h.stage("refuse the probe of a Safety Integrated name", probe_safety)
    on["refusals"] = refusals
    on["capabilityAfter"] = h.stage("capability after the probe", lambda: capability(h))
    require(on["capabilityAfter"]["probe"] in ("available", "mixed", "absent", "error") and on["capabilityAfter"]["lastProbe"], "the capability does not report the last probe")
    after = h.stage("public reads after", lambda: drives_of(h, devices))
    require(after == before, "the public parameter reads changed across the fallback reads")
    on["publicReadsUnchanged"] = True
    on["publicReads"] = before


def body(h):
    h.args.host_args = ()
    devices = gate_off(h)
    gate_on(h, devices)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "ap_", "#369 non-public AdvancedParameters fallback: gate off refusals, per-drive-object probe and p307[0]/p972 reads with the gate on", [
        "Owned scratch CPU 1511-1 PN with catalog default G120C PN, S120 CU320-2 PN and S210 drives; offline engineering only.",
        "GetComposition(\"AdvancedParameters\") uses a composition name the V21 SDK metadata does not document: unsupported, experimental.",
        "Reads only; nothing is written through the fallback."], []).run(body)
