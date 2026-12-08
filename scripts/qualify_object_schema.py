"""Qualify object_schema, object_service_probe and valid_types (issue #364) natively in one owned scratch project.

The owned scratch CPU 1511-1 PN V4.1 gets a virtual TO_PositioningAxis 10.0 (to_create, compiled and saved) and the
newest installed SINAMICS G120C PN (hardware_add without compile, then project_compile with save). On the saved project
the runner reads the schema of the Main block, the CPU device item and a child item reached by childPath, the drive's
device item and, through object_service_probe, its DriveObjectContainer and first drive object, and the technology
object. It checks that values appear only for valuesFor names, that paging with a small maxRows and the returned
cursors gives exactly the rows of one full read, that cursors from another object or forged ones refuse, the typed
refusals (CompositionNotFound, ServiceNotReported, ServiceNotAllowlisted, MethodNotFound), valid_types for the three
contexts, and that every read leaves the saved project unmodified (projectModifiedBefore/After false). It also calls
openness_installations while the owned TIA runs and checks its process row. Whatever V21 refuses is recorded under
boundaries with its exact error. The run passes only if the owned TIA process exits after detach and Host close.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from library_native_harness import Harness, require

DEVICE = "OsDrive"
AXIS = "OsAxis"
SECTIONS = ("attributes", "compositions", "services", "invocations", "creation")
DRIVE_CONTAINER = "Siemens.Engineering.MC.Drives.DriveObjectContainer"
SOFTWARE_CONTAINER = "Siemens.Engineering.HW.Features.SoftwareContainer"
ALLOWLIST = {SOFTWARE_CONTAINER, "Siemens.Engineering.HW.Features.NetworkInterface", DRIVE_CONTAINER,
             "Siemens.Engineering.SW.TechnologicalObjects.Motion.AxisHardwareConnectionProvider",
             "Siemens.Engineering.SW.TechnologicalObjects.Motion.OutputCamMeasuringInputContainer"}
LIMITATIONS = [
    "One owned scratch CPU 1511-1 PN V4.1 with a virtual TO_PositioningAxis 10.0 and one SINAMICS G120C PN (not connected to the "
    "CPU's IO system); the schema of other object kinds, other products (HMI, safety units) and other firmware is not qualified.",
    "Read only: the schema calls never set, invoke, create or delete; the project changes before the reads (to_create, hardware_add, "
    "project_compile) are the fixture, not part of the qualified surface.",
    "Generic valid_types reflects the installed V21 Siemens.Engineering* assemblies of this machine; another update can list other types.",
]


def outcome(h, name, arguments):
    """A tool call whose refusal is recorded, not raised: (error, content)."""
    result = h.client.request("tools/call", {"name": name, "arguments": arguments})
    content = result.get("structuredContent") or {}
    return ((content.get("error") or {"text": result.get("content")}), content) if result.get("isError") else (None, content)


def unmodified(result, label):
    require(result.get("projectModifiedBefore") is False and result.get("projectModifiedAfter") is False,
            "%s: the saved project reads as modified: before %s, after %s" % (label, result.get("projectModifiedBefore"), result.get("projectModifiedAfter")))
    guarantees = result.get("guarantees") or {}
    require(guarantees.get("invoked") is False and guarantees.get("attributesWritten") is False and guarantees.get("created") is False
            and guarantees.get("deleted") is False, "%s: unexpected guarantees %s" % (label, guarantees))


def schema(h, selectors, label, **arguments):
    result = h.tool("object_schema", {"selectors": selectors, **arguments})
    require(result["schemaVersion"] == "object-schema.v1", "Unexpected schema version")
    require(result["guarantees"]["serviceRequested"] is False, "object_schema requested a service")
    unmodified(result, label)
    return result


def summary(result):
    return {"nativeType": result["nativeType"], "sections": result["sections"], "paging": result["paging"], "completeness": result["completeness"],
            "warnings": result["warnings"], "values": result.get("values")}


def rows_of(result):
    return [(section, row) for section in SECTIONS for row in result.get(section) or []]


def expect_error(h, name, arguments, code, label):
    error, _ = outcome(h, name, arguments)
    require(error is not None and error.get("code") == code, "%s: expected %s, got %s" % (label, code, error))
    return {"code": error["code"], "message": error.get("message"), "details": error.get("details")}


def add_axis(h, boundaries):
    payload = {"name": AXIS, "typeIdentifier": "TO_PositioningAxis", "version": "10.0", "parameters": {"VirtualAxis.Mode": 1}}
    try:
        h.apply("to_create", payload)
        return True
    except Exception as error:  # A TO is optional for #364; record what V21 answered and continue without it.
        boundaries["to_create"] = str(error)
        return False


def add_drive(h):
    """The newest installed SINAMICS G120C PN (a type identifier with a /<firmware> suffix), added without compile or save."""
    entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
    rows = sorted((e for e in entries if " PN" in (e.get("typeName") or "") and "/" in e["typeIdentifier"]),
                  key=lambda e: [int(x) for x in e["typeIdentifier"].rsplit("/", 1)[1].split(".") if x.isdigit()])
    require(rows, "No SINAMICS G120C PN with a firmware suffix in the installed catalog")
    h.report["drive"] = {key: rows[-1].get(key) for key in ("typeIdentifier", "typeName", "orderNumber", "version")}
    prepared = h.prepare("hardware_add", {"typeIdentifier": rows[-1]["typeIdentifier"], "deviceName": DEVICE, "itemName": DEVICE + "Item"})
    applied = h.stage("apply hardware_add without compile or save", lambda: h.tool("change_apply", {**h.apply_args(prepared), "compile": False, "save": False}))
    require(applied["state"] == "applied", "The drive was not added")


def installations_with_owned_tia(h):
    pid = h.tool("tia_session_status")["processId"]
    report = h.tool("openness_installations")
    rows = [p for p in report["processes"] if p["processId"] == pid]
    require(len(rows) == 1, "The owned TIA process %s is not listed: %s" % (pid, report["processes"]))
    row = rows[0]
    require(row["major"] == 21 and row["matchesDiscoveredApi"] is True and any(m.startswith("21.") for m in row["matchingInstallations"]),
            "The owned V21 process does not match the registered V21 API: %s" % row)
    require(report["hostConfiguration"]["valid"] is True, "The Host's own configuration is invalid: %s" % report["hostConfiguration"])
    return {"process": row, "hostConfiguration": {k: report["hostConfiguration"][k] for k in ("tiaVersion", "apiDirectory", "apiDirectorySource", "family", "valid")}}


def block_checks(h, plc, report):
    main = {"kind": "block", "name": "Main", "plcPath": plc}
    full = h.stage("object_schema of the Main block, all default sections", lambda: schema(h, main, "Main"))
    require(full["sections"]["attributes"]["total"] > 0 and full["completeness"]["complete"] is True, "No complete attribute listing: %s" % summary(full))
    require(all("value" not in row and "valueStatus" not in row for row in full["attributes"]), "A value was returned without valuesFor")
    require(full["sections"]["creation"]["included"] is False and "creation" not in full, "Creation infos were read without includeCreation")
    report["blockSchema"] = summary(full)
    names = [row["name"] for row in full["attributes"]]
    sensitive = [row["name"] for row in full["attributes"] if row.get("sensitive")]
    report["blockSensitiveAttributes"] = sensitive

    def values():
        wanted = ["Name", "Number", "ProgrammingLanguage", "NoSuchAttribute"] + sensitive[:1]
        result = schema(h, main, "Main valuesFor", includeValues=True, valuesFor=wanted)
        by_name = {row["name"]: row for row in result["attributes"]}
        require(by_name["Name"].get("value") == "Main" and by_name["Number"].get("value") == 1, "Name/Number values differ: %s %s" % (by_name["Name"], by_name["Number"]))
        require(by_name["ProgrammingLanguage"].get("valueStatus") == "read", "ProgrammingLanguage not read: %s" % by_name["ProgrammingLanguage"])
        others = [row["name"] for row in result["attributes"] if ("value" in row or "valueStatus" in row) and row["name"] not in wanted]
        require(not others, "Values returned for names not requested: %s" % others)
        require(result["values"]["notFound"] == ["NoSuchAttribute"], "notFound differs: %s" % result["values"])
        if sensitive:
            require(result["values"]["excluded"] == sensitive[:1] and "value" not in by_name[sensitive[0]], "A sensitive value was read: %s" % result["values"])
        return {"values": result["values"], "rows": {n: by_name[n] for n in wanted if n in by_name}}
    report["blockValues"] = h.stage("object_schema valuesFor reads only the named values (Name, Number, ProgrammingLanguage)", values)

    def paging():
        whole = schema(h, main, "Main full read", includeCreation=True)
        pages, cursor, rows = 0, None, []
        while True:
            page = schema(h, main, "Main page", includeCreation=True, maxRows=7, **({"pageCursor": cursor} if cursor else {}))
            pages += 1
            rows += rows_of(page)
            cursor = page["paging"]["pageCursor"]
            require(page["paging"]["fingerprint"] == whole["paging"]["fingerprint"], "The fingerprint changed between pages")
            if not cursor:
                break
            require(pages < 500, "Paging does not end")
        require(rows == rows_of(whole) and len(rows) == whole["paging"]["totalRows"], "Paged rows differ from the full read (%d vs %d)" % (len(rows), whole["paging"]["totalRows"]))
        return {"pages": pages, "rows": len(rows), "fingerprint": whole["paging"]["fingerprint"], "creationRows": whole["sections"]["creation"]["total"]}
    report["blockPaging"] = h.stage("object_schema pages of 7 rows walked by cursor equal one full read", paging)
    report["blockForgedCursor"] = h.stage("a forged cursor refuses with InvalidCursor", lambda: expect_error(
        h, "object_schema", {"selectors": main, "maxRows": 7, "pageCursor": "os1.7.0000000000000000"}, "InvalidCursor", "forged cursor"))
    return names


def hardware_checks(h, plc, main_names, report, boundaries):
    cpu_path = plc.split("/plc/")[0]
    resolved = h.tool("object_resolve", {"selectors": {"kind": "hardware", "objectPath": cpu_path}})
    selectors = {"kind": "hardware", "objectPath": resolved["identity"]["objectPath"]}
    cpu = h.stage("object_schema of the CPU device item with composition counts and creation infos",
                  lambda: schema(h, selectors, "CPU", includeCompositionCounts=True, includeCreation=True))
    report["cpuSchema"] = summary(cpu)
    compositions = {row["name"]: row for row in cpu["compositions"]}
    require("DeviceItems" in compositions and (compositions["DeviceItems"].get("count") or 0) > 0, "The CPU lists no counted DeviceItems: %s" % compositions)
    services = [row["type"] for row in cpu["services"]]
    report["cpuServices"] = services
    require(SOFTWARE_CONTAINER in services, "The CPU item does not report SoftwareContainer: %s" % services)

    def cursor_elsewhere():
        main_page = schema(h, {"kind": "block", "name": "Main", "plcPath": plc}, "Main page", maxRows=3)
        return expect_error(h, "object_schema", {"selectors": selectors, "maxRows": 3, "pageCursor": main_page["paging"]["pageCursor"]}, "InvalidCursor", "cursor of another object")
    report["cursorOfAnotherObject"] = h.stage("a cursor of the Main block refuses on the CPU item", cursor_elsewhere)

    def child():
        result = schema(h, selectors, "CPU child", childPath=[{"composition": "DeviceItems", "index": 0}], includeValues=True, valuesFor=["Name"])
        require(result["childPath"] and result["attributes"], "No child schema: %s" % summary(result))
        name = next(row for row in result["attributes"] if row["name"] == "Name")
        require(name.get("valueStatus") == "read" and name.get("value"), "The child's Name was not read: %s" % name)
        by_name = schema(h, selectors, "CPU child by name", childPath=[{"composition": "DeviceItems", "name": name["value"]}], includeAttributes=False)
        require(by_name["nativeType"] == result["nativeType"], "The child found by name differs from index 0")
        return {"nativeType": result["nativeType"], "name": name["value"], "sections": result["sections"]}
    report["cpuChild"] = h.stage("object_schema childPath DeviceItems[0] and by its name", child)
    report["compositionNotFound"] = h.stage("a childPath through an unlisted composition refuses with CompositionNotFound", lambda: expect_error(
        h, "object_schema", {"selectors": selectors, "childPath": [{"composition": "NoSuchComposition", "index": 0}]}, "CompositionNotFound", "unlisted composition"))

    def service_types():
        result = h.tool("valid_types", {"selectors": selectors, "context": "service"})
        unmodified(result, "valid_types service")
        listed = sorted(row["fullName"] for row in result["types"])
        require(listed == sorted(set(services)), "valid_types service differs from object_schema services: %s vs %s" % (listed, services))
        return {"types": len(listed)}
    report["validTypesService"] = h.stage("valid_types service equals the services object_schema lists", service_types)

    def creation_types():
        result = h.tool("valid_types", {"selectors": selectors, "context": "creation", "compositionName": "DeviceItems"})
        unmodified(result, "valid_types creation")
        return {"types": [row["fullName"] for row in result["types"]][:20], "totalRows": result["paging"]["totalRows"]}
    report["validTypesCreation"] = h.stage("valid_types creation for the CPU's DeviceItems", creation_types)

    def generic_types():
        first = h.tool("valid_types", {"selectors": selectors, "context": "generic", "methodName": "GetService", "maxRows": 50})
        unmodified(first, "valid_types generic")
        names, offset, result = [], 0, first
        while True:
            names += [row["fullName"] for row in result["types"]]
            offset = result["paging"]["nextOffset"]
            if offset is None:
                break
            result = h.tool("valid_types", {"selectors": selectors, "context": "generic", "methodName": "GetService", "maxRows": 50, "offset": offset})
        require(len(names) == first["paging"]["totalRows"] and len(set(names)) == len(names), "Generic paging lost or repeated rows")
        require(SOFTWARE_CONTAINER in names and DRIVE_CONTAINER in names, "GetService<T> types lack SoftwareContainer or DriveObjectContainer")
        return {"method": first["method"], "types": len(names), "assemblies": first.get("assemblies")}
    report["validTypesGeneric"] = h.stage("valid_types generic for GetService<T> lists the service types, paged by offset", generic_types)
    report["methodNotFound"] = h.stage("valid_types generic of an unknown method refuses with MethodNotFound", lambda: expect_error(
        h, "valid_types", {"selectors": selectors, "context": "generic", "methodName": "NoSuchMethod"}, "MethodNotFound", "unknown method"))

    def software_container():
        result = h.tool("object_service_probe", {"selectors": selectors, "serviceType": SOFTWARE_CONTAINER})
        unmodified(result, "SoftwareContainer")
        require(result["guarantees"]["serviceRequested"] is True and "SoftwareContainer" in result["nativeType"], "Unexpected service result: %s" % summary(result))
        return summary(result)
    report["softwareContainer"] = h.stage("object_service_probe SoftwareContainer of the CPU item", software_container)
    # A device item's GetServiceInfos lists the services of its class (the CPU lists the drive services too, 9 December),
    # so a reported, allowlisted type can still be absent: GetService returns null and the probe says ServiceUnavailable.
    if DRIVE_CONTAINER in services:
        report["reportedButNull"] = h.stage("object_service_probe DriveObjectContainer, reported by the CPU item, answers ServiceUnavailable", lambda: expect_error(
            h, "object_service_probe", {"selectors": selectors, "serviceType": DRIVE_CONTAINER}, "ServiceUnavailable", "reported but null"))
    absent = next(s for s in sorted(ALLOWLIST) if s not in services)
    report["serviceNotReported"] = h.stage("object_service_probe of an allowlisted service the CPU item does not report refuses with ServiceNotReported",
                                           lambda: dict(expect_error(h, "object_service_probe", {"selectors": selectors, "serviceType": absent}, "ServiceNotReported", "not reported"), serviceType=absent))
    other = next((s for s in services if s not in ALLOWLIST), None)
    if other:
        report["serviceNotAllowlisted"] = h.stage("object_service_probe of a reported service outside the allowlist refuses with ServiceNotAllowlisted",
                                                  lambda: dict(expect_error(h, "object_service_probe", {"selectors": selectors, "serviceType": other}, "ServiceNotAllowlisted", "not allowlisted"), serviceType=other))
    else:
        boundaries["serviceNotAllowlisted"] = "The CPU item reports only allowlisted services: %s" % services


def drive_checks(h, report, boundaries):
    observed = h.tool("drive_observe", {"maxItems": 2000})
    drives = [d for d in observed["drives"] if "/devices/%s/" % DEVICE in d["hardwarePath"] + "/"]
    require(len(drives) == 1, "Expected one listed drive: %s" % [d["hardwarePath"] for d in observed["drives"]])
    path = drives[0]["hardwarePath"]
    resolved = h.tool("object_resolve", {"selectors": {"kind": "hardware", "objectPath": path}})
    selectors = {"kind": "hardware", "objectPath": resolved["identity"]["objectPath"]}

    def item():
        result = schema(h, selectors, "drive item")
        services = [row["type"] for row in result["services"]]
        require(DRIVE_CONTAINER in services, "The drive item does not report DriveObjectContainer: %s" % services)
        return {"hardwarePath": path, "services": services, **summary(result)}
    report["driveItem"] = h.stage("object_schema of the drive's device item reports DriveObjectContainer", item)

    def container():
        result = h.tool("object_service_probe", {"selectors": selectors, "serviceType": DRIVE_CONTAINER, "includeCompositionCounts": True})
        unmodified(result, "DriveObjectContainer")
        return {"isEngineeringObject": result["isEngineeringObject"], "compositions": result.get("compositions"), **summary(result)}
    probe = report["driveContainer"] = h.stage("object_service_probe DriveObjectContainer of the drive item", container)
    if not probe["isEngineeringObject"] or not any(row["name"] == "DriveObjects" for row in probe.get("compositions") or []):
        boundaries["driveObjects"] = "DriveObjectContainer lists no DriveObjects composition: %s" % probe.get("compositions")
        return

    def drive_object():
        error, result = outcome(h, "object_service_probe", {"selectors": selectors, "serviceType": DRIVE_CONTAINER,
                                                            "serviceChildPath": [{"composition": "DriveObjects", "index": 0}], "includeCreation": True})
        require(error is None, "The first drive object is not reachable: %s" % error)
        unmodified(result, "DriveObject")
        return summary(result)
    report["driveObject"] = h.stage("object_service_probe serviceChildPath DriveObjects[0] reads the first drive object's schema", drive_object)


def axis_checks(h, plc, report, boundaries):
    resolved = h.tool("object_resolve", {"selectors": {"kind": "technology", "name": AXIS, "plcPath": plc}})
    selectors = {"kind": "technology", "objectPath": resolved["identity"]["objectPath"]}

    def axis():
        result = schema(h, selectors, "axis", includeValues=True, valuesFor=["Name"])
        name = next((row for row in result["attributes"] if row["name"] == "Name"), None)
        require(name and name.get("value") == AXIS, "The axis Name was not read: %s" % name)
        return {"services": [row["type"] for row in result["services"]], **summary(result)}
    schema_row = report["axisSchema"] = h.stage("object_schema of the technology object with its Name value", axis)
    for service in schema_row["services"]:
        if service in ALLOWLIST:
            def probe(service=service):
                error, result = outcome(h, "object_service_probe", {"selectors": selectors, "serviceType": service})
                if error is not None:  # A reported type the object does not provide answers ServiceUnavailable.
                    require(error.get("code") == "ServiceUnavailable", "%s: unexpected refusal %s" % (service, error))
                    return {"code": error["code"], "message": error.get("message")}
                unmodified(result, service)
                return summary(result)
            report.setdefault("axisServices", {})[service] = h.stage("object_service_probe %s of the axis" % service.rsplit(".", 1)[1], probe)
    if not any(service in ALLOWLIST for service in schema_row["services"]):
        boundaries["axisServices"] = "The axis reports no allowlisted service: %s" % schema_row["services"]


def body(h):
    plc = h.owned_scratch("object schema")
    h.watch_owned_tia()
    report = h.report["observations"] = {}
    boundaries = h.report["boundaries"] = {}
    report["opennessInstallations"] = h.stage("openness_installations lists the owned V21 TIA process", lambda: installations_with_owned_tia(h))
    axis = add_axis(h, boundaries)  # compiled and saved, so the reads below start from a saved project
    main_names = block_checks(h, plc, report)
    hardware_checks(h, plc, main_names, report, boundaries)
    if axis:
        axis_checks(h, plc, report, boundaries)
    # The drive comes last: on 9 December one hardware_add of the G120C PN ended with the owned TIA gone.
    try:
        add_drive(h)
        h.apply("project_compile", {})
    except Exception as error:
        boundaries["driveAdd"] = {"drive": h.report.get("drive"), "error": str(error)[:2000]}
        return
    drive_checks(h, report, boundaries)
    status = h.tool("tia_session_status")
    report["finalSessionStatus"] = {key: status.get(key) for key in ("ownsPortalProcess", "projects")}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "os_", "Object schema reads in one owned scratch CPU 1511-1 PN with a virtual axis and a SINAMICS G120C PN", LIMITATIONS, []).run(body)
