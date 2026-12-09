"""Qualify project_estate_inventory (#366) natively on owned fixtures: one device, drive and network inventory across several
unopened project files (a CPU with a networked G120C PN, a CPU with a G220 and an S210, a CPU only, an archive), with
per-project failures (a corrupt project, an older project, a local session file, a missing path), compared row for row with
device_inventory and drive_observe on the same projects opened directly, and the originals unchanged (content hashes)."""
from __future__ import annotations

import argparse
import hashlib
import os
from pathlib import Path

from library_native_harness import Harness, require
from probe_safety_kinds import change
from qualify_drives import outcome

# Catalog entries with a /<firmware> suffix, as the 8 December 2026 drive family probe used them (drive-activation-20261208.md).
G120C = "OrderNumber:6SL3210-1KE32-4UF1/4.7.14"
G220 = "OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220"
S210 = "OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210"


def key(path):
    return os.path.normcase(os.path.abspath(path))


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def folder_hash(path):
    """Content hash of every file below a folder (relative path, size, bytes): the saved state the inventory must not change."""
    digest = hashlib.sha256()
    folder = Path(path)
    for file in sorted(p for p in folder.rglob("*") if p.is_file()):
        digest.update(("%s\n%d\n" % (file.relative_to(folder).as_posix(), file.stat().st_size)).encode())
        digest.update(file.read_bytes())
    return digest.hexdigest()


def interface(h, device):
    rows = sorted((r for r in h.tool("hardware_inspect", {"maxItems": 2000})["items"]
                   if r["path"].startswith(device + "/") and r.get("network", {}).get("nodes")), key=lambda r: r["path"])
    require(rows, "No network interface under " + device)
    return rows[0]


def catalog_entry(h, text, identifier):
    found = [e for e in h.tool("hardware_catalog_search", {"filter": text, "maxItems": 400})["entries"] if e.get("typeIdentifier") == identifier]
    require(found, "The installed catalog lacks " + identifier)
    return identifier


def project_path(h):
    return h.tool("tia_session_status")["projects"][0]["path"]


def build_fixtures(h):
    facts = h.report["fixtureFacts"] = {"catalog": {"G120C": G120C, "G220": G220, "S210": S210}}

    # --- Project A: the scratch CPU and a G120C PN on its PROFINET IO system with explicit addresses.
    plc = h.owned_scratch("A (CPU + G120C PN)")
    devices = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]
    catalog_entry(h, "G120C PN", G120C)
    controller = interface(h, devices + "ScratchStation")
    change(h, "network_configure", {"hardwarePath": controller["path"], "nodeName": controller["network"]["nodes"][0]["name"], "subnetName": "EstateNet",
                                    "attributes": {"Address": "192.0.2.10", "SubnetMask": "255.255.255.0"}}, {})
    controller = interface(h, devices + "ScratchStation")
    change(h, "hardware_add", {"typeIdentifier": G120C, "deviceName": "DrvG120C", "itemName": "DrvG120CItem"}, {}, compile=False)
    port = interface(h, devices + "DrvG120C")
    change(h, "network_configure", {"hardwarePath": port["path"], "nodeName": port["network"]["nodes"][0]["name"], "subnetName": "EstateNet",
                                    "attributes": {"Address": "192.0.2.21", "SubnetMask": "255.255.255.0"}}, {}, compile=False)
    port = interface(h, devices + "DrvG120C")
    change(h, "network_io_assign", {"hardwarePath": port["path"], "connectorIndex": 0, "controllerHardwarePath": controller["path"], "controllerIndex": 0,
                                    "createIoSystemName": "EstateIoSystem"}, {"plcPath": plc})
    facts["A"] = {"path": project_path(h), "controllerInterface": controller["path"], "driveInterface": port["path"]}
    h.stage("close A", lambda: h.tool("tia_detach"))

    # --- Project B: the scratch CPU with a G220 and an S210, not networked; its archive is a further input.
    h.owned_scratch("B (CPU + G220 + S210)")
    for name, text, identifier in (("DrvG220", "G220", G220), ("DrvS210", "S210", S210)):
        catalog_entry(h, text, identifier)
        h.apply_prepared("hardware_add", h.prepare("hardware_add", {"typeIdentifier": identifier, "deviceName": name, "itemName": name + "Item"}), deferred=True)
    h.apply("project_compile", {})
    archive = h.stage("archive B", lambda: h.tool("project_archive", {}))["archive"]
    facts["B"] = {"path": project_path(h), "archive": archive}
    h.stage("close B", lambda: h.tool("tia_detach"))

    # --- Project C: the scratch CPU only (no drive).
    h.owned_scratch("C (CPU only)")
    facts["C"] = {"path": project_path(h)}
    h.stage("close C", lambda: h.tool("tia_detach"))
    return facts


def failing_inputs(h):
    folder = h.directory / "inputs"
    (folder / "Broken").mkdir(parents=True)
    broken = folder / "Broken" / "Broken.ap21"
    broken.write_bytes(b"not a TIA project\n" * 64)
    (folder / "Old.ap20").write_bytes(b"older\n")
    (folder / "Session.als21").write_bytes(b"session\n")
    (folder / "readme.txt").write_text("not a project", encoding="utf-8")
    return folder, broken


def page(h, report, section, index):
    rows, offset = [], 0
    while offset is not None:
        chunk = h.tool("project_estate_inventory", {"request": {"reportId": report, "section": section, "projectIndex": index, "rowOffset": offset, "maxRows": 7}})
        rows.extend(chunk["rows"])
        offset = chunk["nextRowOffset"]
    return rows


def device_inventory(h):
    rows, first = [], h.tool("device_inventory", {"count": 200})
    rows.extend(first["rows"])
    snapshot, offset = first["snapshot"]["snapshotId"], first.get("nextOffset")
    while offset is not None:
        chunk = h.tool("device_inventory", {"snapshotId": snapshot, "offset": offset, "count": 200})
        rows.extend(chunk["rows"])
        offset = chunk.get("nextOffset")
    return rows


def value(row, field):
    item = (row.get("configured") or {}).get(field) or {}
    return item.get("value") if item.get("state") == "available" else None


def body(h):
    facts = build_fixtures(h)
    folder, broken = failing_inputs(h)
    missing = str(folder / "Missing.ap21")
    a, b, c, z = facts["A"]["path"], facts["B"]["path"], facts["C"]["path"], facts["B"]["archive"]["path"]
    hashed = {"A": Path(a).parent, "B": Path(b).parent, "C": Path(c).parent, "inputs": folder}

    def hashes():
        result = {name: folder_hash(path) for name, path in hashed.items()}
        result["archive"] = sha(z)
        return result

    names = {key(a): "A", key(b): "B", key(c): "C", key(z): "Z", key(missing): "missing", key(broken): "broken",
             key(folder / "Old.ap20"): "old", key(folder / "Session.als21"): "session"}

    # --- The inventory with the default openMode (originalReadOnly: each original opened as a secondary, read-only project),
    # in an empty owned Portal; the originals are hashed before and after.
    h.owned_portal("inventory")
    before = hashes()
    run = h.stage("project_estate_inventory", lambda: h.tool("project_estate_inventory", {"request": {
        "projects": [a, b, c, z, missing], "folder": str(folder), "recursive": True, "extensions": [".ap21", ".ap20", ".als21"], "format": "csv"}}))
    rows = {names.get(key(x["path"]), x["path"]): x for x in run["projects"]}
    index = {name: row["index"] for name, row in rows.items()}
    h.report["inventorySummary"] = {name: {k: row.get(k) for k in ("index", "status", "kind", "fileVersion", "opened", "openedFrom", "openMode", "copiedFiles", "closed", "readOnly",
                                                                  "workingCopyDeleted", "projectName", "projectVersion", "usedProducts", "counts", "truncated", "warnings", "error",
                                                                  "sourceState", "elapsedSeconds")} for name, row in rows.items()}
    h.report["inventoryAggregate"] = {k: run.get(k) for k in ("reportId", "complete", "incompleteReasons", "aggregate", "readOnly", "resolution", "portal", "elapsedSeconds", "artifacts")}

    def unchanged(label, reference):
        def check():
            after = hashes()
            require(after == reference, "%s: a source changed: before %s after %s" % (label, reference, after))
            return {"contentHashes": after}
        return check
    h.stage("no original changed (content hashes)", unchanged("originalReadOnly", before))

    def outcomes():
        observed = {name: row["status"] for name, row in rows.items()}
        expected = {"A": "inventoried", "B": "inventoried", "C": "inventoried", "Z": "inventoried",
                    "missing": "failed", "broken": "failed", "old": "failed", "session": "failed"}
        require(observed == expected, "Per-project outcomes differ: %s" % observed)
        codes = {name: row["error"]["code"] for name, row in rows.items() if row["status"] == "failed"}
        require(codes["missing"] == "InputNotFound" and codes["old"] == "UpgradeRequired" and codes["session"] == "UnsupportedInput", "Host-side refusals differ: %s" % codes)
        require(codes["broken"] in ("InputOpenFailed", "ProjectLocked"), "A corrupt project must fail per project: %s" % rows["broken"]["error"])
        require(rows["old"]["fileVersion"] == 20, "The older project keeps its file version")
        aggregate = run["aggregate"]
        require(aggregate["inventoried"] == 4 and aggregate["failed"] == 4 and aggregate["notRun"] == 0 and aggregate["outcomeUnknown"] == 0, "Aggregate differs: %s" % aggregate)
        for name in ("A", "B", "C", "Z"):
            row = rows[name]
            require(row["opened"] is True and row["closed"] is True and row["readOnly"] is True and row["saved"] is False and row["upgraded"] is False
                    and row["openMode"] == "originalReadOnly" and row["openedFrom"] == ("ownedArchiveRetrieval" if name == "Z" else "originalReadOnly"),
                    name + " was not opened read-only and closed")
            require(row["modifiedInMemoryAfter"] is False, name + " was modified in memory by the read")
        require(not run["readOnly"]["projectsLeftOpen"] and not run["readOnly"]["sourcesChanged"], "A project was left open or its source changed")
        require(run["complete"] is True, "A run with only per-project failures is complete: %s" % run["incompleteReasons"])
        require(h.tool("tia_session_status").get("projects") in (None, []), "The inventory left a project open in the Portal")
        return {"codes": codes, "nativeMessages": {n: rows[n]["error"].get("nativeMessage") for n in codes}}
    h.stage("per-project outcomes and failures", outcomes)

    swept = {name: {section: page(h, run["reportId"], section, index[name]) for section in ("devices", "drives", "interfaces")} for name in ("A", "B", "C", "Z")}
    h.report["sweptRows"] = swept

    def drives_and_network():
        a_drives, b_drives, c_drives = swept["A"]["drives"], swept["B"]["drives"], swept["C"]["drives"]
        require(len(a_drives) >= 1 and all("/devices/DrvG120C" in d["devicePath"] for d in a_drives), "A: the G120C drive row differs: %s" % a_drives)
        require({"DrvG220", "DrvS210"} <= {d["devicePath"].rsplit("/", 1)[-1] for d in b_drives}, "B: G220 and S210 rows differ: %s" % b_drives)
        require(not c_drives and not any(d["drives"] for d in swept["C"]["devices"]), "C has no drive")
        for d in a_drives + b_drives:
            require(d["orderNumber"] or d["orderNumberInferred"], "A drive row has no order number: %s" % d)
            require(d["firmwareProvenance"] in ("native", "inferredFromTypeIdentifier"), "Firmware is neither native nor marked inferred: %s" % d)
            require(d["firmware"] is None or d["firmwareInferred"] is None, "A native firmware must not carry an inferred value: %s" % d)
        require(len(b_drives) == 2 and all(d["identityFrom"] == "headModule" and d["componentItems"] for d in b_drives),
                "B: a G220/S210 drive control item exposes no identity; its head module's identity and its motor component are expected: %s" % b_drives)
        require(all(d["firmwareProvenance"] == "native" for d in a_drives + b_drives), "Every fixture drive has a native firmware: %s" % [d["firmwareProvenance"] for d in a_drives + b_drives])
        require(any(r["commissioning"] for r in swept["B"]["interfaces"] if "/devices/DrvG220/" in r["itemPath"])
                and any(r["commissioning"] for r in swept["B"]["interfaces"] if "/devices/DrvS210/" in r["itemPath"]), "B: the G220 and S210 commissioning interfaces are classified")
        g120c = a_drives[0]
        pn = [n for n in g120c["network"] if n["ip"] == "192.0.2.21"]
        require(pn and pn[0]["role"] == "profinetIo" and pn[0]["pnDeviceName"], "A: the G120C network identity lacks the configured IP or PROFINET name: %s" % g120c["network"])
        cpu = [r for r in swept["A"]["interfaces"] if r["ip"] == "192.0.2.10"]
        require(cpu and cpu[0]["role"] == "profinetIo" and not cpu[0]["commissioning"], "A: the CPU interface row differs: %s" % cpu)
        commissioning = [r for name in ("A", "B", "Z") for r in swept[name]["interfaces"] if r["commissioning"]]
        for row in commissioning:
            require(row["role"] == "ethernetNoIo" and row["interfaceType"] == "Ethernet", "A commissioning interface is classified by role: %s" % row)
        excluded = [(d["hardwarePath"], x) for d in a_drives + b_drives for x in d["excludedInterfaces"]]
        for path, x in excluded:
            require(not any(n["itemPath"] == x["itemPath"] for d in a_drives + b_drives for n in d["network"]), "An excluded interface is still in a drive's network identity")
        return {"commissioningInterfaces": [{k: r[k] for k in ("itemPath", "interfaceLabel", "interfaceType", "operatingMode", "ioConnectors", "ioControllers", "role")} for r in commissioning],
                "excluded": [{"drive": p, **x} for p, x in excluded],
                "driveIdentity": [{k: d.get(k) for k in ("hardwarePath", "typeIdentifier", "orderNumber", "orderNumberInferred", "firmware", "firmwareInferred", "firmwareProvenance", "firmwareSource",
                                                         "identityFrom", "driveObjectNumbers", "headModuleName", "componentItems", "network", "excludedInterfaces")} for d in a_drives + b_drives]}
    h.stage("drive identity, firmware provenance and network identity per interface", drives_and_network)

    def archive_equals_project():
        strip = lambda rows: [{k: v for k, v in r.items()} for r in rows]
        require(strip(swept["Z"]["drives"]) == strip(swept["B"]["drives"]) and strip(swept["Z"]["devices"]) == strip(swept["B"]["devices"]),
                "The archive of B must inventory as B")
        return {"drives": len(swept["Z"]["drives"]), "devices": len(swept["Z"]["devices"])}
    h.stage("the archive inventories as the project it archives", archive_equals_project)

    def artifacts():
        for kind in ("json", "csv"):
            artifact = run["artifacts"][kind]
            data = Path(artifact["path"]).read_bytes()
            require(sha(artifact["path"]) == artifact["sha256"] and len(data) == artifact["bytes"], kind + " report digest or size differs")
        csv = Path(run["artifacts"]["csv"]["path"]).read_text(encoding="utf-8-sig").splitlines()
        require(csv[0].startswith('"projectIndex","projectPath","projectName","fileVersion","projectStatus","section"'), "CSV header differs: " + csv[0])
        require(sum(',"failure",' in line for line in csv[1:]) == 4, "CSV failure rows differ")
        require(any(',"drive",' in line and "192.0.2.21" in line for line in csv[1:]), "CSV lacks the G120C drive row with its IP")
        return {kind: run["artifacts"][kind] for kind in ("json", "csv")} | {"csvLines": len(csv)}
    h.stage("retained JSON and CSV report with digest and size", artifacts)

    # --- openMode workingCopy: each project's folder copied into an owned working copy opened primary (the archive retrieved
    # primary); the rows must equal the read-only open and the copies must be deleted.
    copied = h.stage("project_estate_inventory workingCopy", lambda: h.tool("project_estate_inventory", {"request": {
        "projects": [a, b, c, z], "openMode": "workingCopy"}}))
    h.report["workingCopy"] = {"summary": [{k: x.get(k) for k in ("index", "status", "openedFrom", "openMode", "readOnly", "copiedFiles", "workingCopyDeleted", "counts", "error", "warnings")}
                                           for x in copied["projects"]], "aggregate": copied["aggregate"]}

    def working_copy_rows():
        for i, name in enumerate(("A", "B", "C", "Z")):
            row = copied["projects"][i]
            require(row["status"] == "inventoried" and row["workingCopyDeleted"] is True and row["readOnly"] is False
                    and row["openedFrom"] == ("ownedArchiveRetrieval" if name == "Z" else "ownedWorkingCopy"), name + ": the working copy was not read and deleted: %s" % row)
            for section in ("devices", "drives", "interfaces"):
                require(page(h, copied["reportId"], section, i) == swept[name][section], "%s: %s rows from the working copy differ from the read-only open" % (name, section))
        require(hashes() == before, "workingCopy: a source changed")
        return {"sameRows": True, "originalsUnchanged": True, "copiedFiles": [x.get("copiedFiles") for x in copied["projects"]]}
    h.report["workingCopy"]["comparison"] = h.stage("workingCopy rows equal the read-only open; originals unchanged", working_copy_rows)

    # --- Direct reads of the same projects: device_inventory and drive_observe on each project opened directly.
    def direct(name, path):
        def check():
            h.tool("project_open", {"path": path, "readOnly": True})
            try:
                inventory = device_inventory(h)
                error, observed = outcome(h, "drive_observe", {"maxItems": 2000, "parameterNumbers": [1], "includeComponents": False, "includeReadParameters": False})
            finally:
                h.tool("project_close", {})
            require(error is None, "drive_observe failed on %s: %s" % (name, error))
            by_path = {r["path"]: r for r in inventory}
            observed_identity = {d["hardwarePath"]: d["identity"] for d in observed["drives"]}
            unlisted = []
            for device in swept[name]["devices"]:
                require(device["devicePath"] in by_path, "%s: device %s is not in device_inventory" % (name, device["devicePath"]))
                if device["headModulePath"]:
                    head = by_path[device["headModulePath"]]
                    require(value(head, "typeIdentifier") == device["typeIdentifier"], "%s: head type of %s differs" % (name, device["devicePath"]))
                    for field, key in (("mlfb", "orderNumber"), ("firmware", "firmware")):
                        if value(head, field) is not None:
                            require(value(head, field) == device[key], "%s: head %s of %s differs from device_inventory: %s vs %s" % (name, field, device["devicePath"], device, head))
                        elif device[key] is not None:
                            # device_inventory reports the attribute notExposed (not listed in GetAttributeInfos); the estate read it by
                            # name, and drive_observe's identity of the same item must carry the same native value.
                            same = observed_identity.get(device["headModulePath"]) or {}
                            require(same.get(key) == device[key], "%s: %s %s read by name differs from drive_observe: %s" % (name, device["devicePath"], key, same))
                            unlisted.append({"item": device["headModulePath"], "field": key, "value": device[key], "deviceInventoryState": (head["configured"].get(field) or {}).get("state")})
            require({r["path"] for r in inventory if r["kind"] == "device"} == {d["devicePath"] for d in swept[name]["devices"]}, name + ": the device sets differ")
            native = {d["hardwarePath"]: d for d in observed["drives"] if not d.get("driveObjectsListedAt")}
            components = {d["hardwarePath"]: d["driveObjectsListedAt"] for d in observed["drives"] if d.get("driveObjectsListedAt")}
            # drive_observe folds an item whose every drive object is listed at another item into that row (driveObjectsAlsoListedAt).
            components.update({item: d["hardwarePath"] for d in observed["drives"] for item in d.get("driveObjectsAlsoListedAt") or []})
            require(set(native) == {d["hardwarePath"] for d in swept[name]["drives"]}, "%s: drive sets differ: %s vs %s" % (name, sorted(native), [d["hardwarePath"] for d in swept[name]["drives"]]))
            require(components == {c["hardwarePath"]: d["hardwarePath"] for d in swept[name]["drives"] for c in d["componentItems"]}, name + ": component items differ from drive_observe")
            heads = {d["devicePath"]: d for d in swept[name]["devices"]}
            for drive in swept[name]["drives"]:
                n = native[drive["hardwarePath"]]
                require(n["typeIdentifier"] == drive["typeIdentifier"], "%s: drive %s type differs" % (name, drive["hardwarePath"]))
                if drive["identityFrom"] == "driveItem":
                    require(n["identity"]["orderNumber"] == drive["orderNumber"] and n["identity"]["firmware"] == drive["firmware"],
                            "%s: drive %s identity differs from drive_observe: %s vs %s" % (name, drive["hardwarePath"], n["identity"], drive))
                else:
                    head = heads[drive["devicePath"]]
                    require(drive["identityFrom"] == "headModule" and n["identity"]["orderNumber"] is None and n["identity"]["firmware"] is None
                            and drive["orderNumber"] == head["orderNumber"] and drive["orderNumberSource"].startswith(head["headModulePath"] + "@") and drive["firmware"] == head["firmware"],
                            "%s: drive %s head-module identity differs: %s vs %s" % (name, drive["hardwarePath"], drive, head))
                require([o.get("driveObjectNumber") for o in n["driveObjects"]] == drive["driveObjectNumbers"], "%s: drive object numbers differ" % name)
            ips = {value(r, "ip") for r in inventory if value(r, "ip")}
            require({r["ip"] for r in swept[name]["interfaces"] if r["ip"]} <= {ip for v in ips for ip in v.split("; ")}, name + ": interface IPs are not in device_inventory")
            return {"deviceRows": len(inventory), "drives": len(native), "componentItems": components, "unlistedAttributeReads": unlisted}
        return check
    for name, path in (("A", a), ("B", b), ("C", c)):
        h.stage(name + " rows equal device_inventory and drive_observe on the project opened directly", direct(name, path))
    h.stage("close inventory session", lambda: h.tool("tia_detach"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "pe_", "V21 project_estate_inventory: devices, drives and network identity across unopened project files", [
        "Owned scratch projects only: a CPU 1511-1 PN with a G120C PN on its IO system, a CPU with an unnetworked G220 and S210, a CPU alone, and the archive of the second.",
        "No UMAC-protected or multiuser project is opened (the session file and older project are refused before any native call); no project locked by another Portal.",
        "The time budget, project timeout and a lost worker are covered by the offline tests only."], []).run(body)
