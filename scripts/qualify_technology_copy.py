"""Qualify to_copy (#355) natively in one owned scratch CPU 1511-1 PN with a SINAMICS G120C PN on its IO system.

Fixture: a virtual TO_PositioningAxis CpAxis 10.0 (VirtualAxis.Mode 1, Modulo.Enable, Modulo.Length 720) with a TO_OutputCam
child CpCam, and a real TO_SpeedAxis CpSpeed 10.0 whose actor is connected (to_connect) to the drive object's main telegram.
Each copy is prepared and applied through the MCP change tools and read back through the change receipt and technology_read:

- refusals at prepare change nothing: a copy name that a technology object or a block already uses, a DB number already in use,
  duplicate copy names, keepDriveConnection without acknowledgement, a missing target group, a TO_OutputCam into a group;
- three copies of the connected CpSpeed with explicit names and numbers (one allocated): the receipt lists the previewed
  numbers, sampled parameters equal the source, technology_read shows each copy's actor disconnected; compile=false (a real
  axis does not compile unconnected), then change_restore returns to the checkpoint and the copies are gone;
- keepDriveConnection with acknowledgement: what V21 does is recorded (applied with the connection kept, or refused), then restored;
- two copies of CpAxis into a new TO group CpLine (createTargetGroup), one number requested: PLC compile and save, group path,
  numbers, the copied output cam children and Modulo.Length read back through technology_read;
- a copy of the child CpCam inside CpAxis, compiled and saved; replaceExisting over one CpLine copy, compiled and saved;
- interruption: three copies of CpSpeed are applied and the exact worker (and the owned TIA) is terminated once the journal shows
  the first copy verified; a fresh Host reconciles the admission once, the journal's progress row names exactly which copies were
  created, and the checkpoint archive retrieved by its hash holds no copy.

Whatever V21 refuses natively is recorded under boundaries with its exact error.
"""
from __future__ import annotations

import argparse
import subprocess
import time
from pathlib import Path

from library_native_harness import Harness, require
from qualify_drives import DEVICE, observe, outcome, handle
from qualify_interruption import alive, children, read_json, wait_until
from qualify_motion_connections import Run, SPEED, AXIS, SUBNET, IO_SYSTEM, DRIVE_ADDRESS
from qualify_reliability import terminate_owned_test_worker

CAM = ("TO_OutputCam", "10.0")
LIMITATIONS = [
    "One owned scratch CPU 1511-1 PN V4.1 with one SINAMICS G120C PN (not commissioned in Startdrive); TO_SpeedAxis, TO_PositioningAxis "
    "(virtual) and TO_OutputCam 10.0 only. Other CPUs, TO types and versions, TO_Cam (needs a technology CPU) and measuring inputs are not exercised.",
    "The copied speed axes are not compiled: a real axis does not compile unconnected, and connecting each copy to a drive of its own is a separate to_connect.",
    "Parameter equality is a sample (24 scalars, one array element, one non-scalar value per copy), not every parameter.",
    "Engineering only; nothing is downloaded and no axis moves; the drive is never compiled.",
]


def add_drive(h):
    """The newest installed SINAMICS G120C PN whose type identifier carries a /<firmware> suffix, added without compile or save."""
    entries = h.tool("hardware_catalog_search", {"filter": "G120C PN", "maxItems": 200})["entries"]
    rows = [e for e in entries if " PN" in (e.get("typeName") or "") and "/" in e.get("typeIdentifier", "")]
    rows.sort(key=lambda e: [int(x) for x in e["typeIdentifier"].rsplit("/", 1)[1].lstrip("V").split(".") if x.isdigit()])
    require(rows, "No SINAMICS G120C PN with a firmware suffix in the installed catalog")
    h.report["drive"] = rows[-1]
    prepared = h.prepare("hardware_add", {"typeIdentifier": rows[-1]["typeIdentifier"], "deviceName": DEVICE, "itemName": DEVICE + "Item"})
    applied = h.stage("apply hardware_add without compile or save", lambda: h.tool("change_apply", {**h.apply_args(prepared), "compile": False, "save": False}))
    require(applied["state"] == "applied", "The drive was not added")


class Copy:
    def __init__(self, h):
        self.h, self.run = h, Run(h)
        h.report.update(copies={}, refusals={}, interruption={})

    def to(self, *names):
        return self.run.to(*names)

    def inventory(self):
        """Every technology object as (path below the PLC, type); relative, so a retrieved copy of the project compares equal."""
        rows = self.h.tool("technology_read", {"plcPath": self.run.plc, "maxItems": 500})["technologyObjects"]
        return sorted((r["path"][len(self.run.plc):], r["systemLibraryType"]) for r in rows)

    def listed(self, path, kind):
        return (path[len(self.run.plc):], kind) in self.inventory()

    def read(self, path, prefix=None):
        return self.h.tool("technology_read", {"plcPath": self.run.plc, "technologyPath": path, "maxItems": 2000, **({"parameterPrefix": prefix} if prefix else {})})

    def prepare(self, label, payload):
        return self.h.stage("prepare " + label, lambda: self.h.tool("change_prepare", {"kind": "to_copy", "payload": payload, "plcPath": self.run.plc}))

    def refuse(self, label, payload, code):
        def check():
            before = self.inventory()
            error = self.h.call_error("change_prepare", {"kind": "to_copy", "payload": payload, "plcPath": self.run.plc})
            require(error.get("code") == code, "Expected %s, observed %s: %s" % (code, error.get("code"), error.get("message")))
            require(self.inventory() == before, "The refused preparation changed the technology objects")
            return {"code": error.get("code"), "message": error.get("message")}
        self.h.report["refusals"][label] = self.h.stage("refuse " + label, check)

    def apply(self, label, prepared, compile):
        h = self.h
        def run():
            error, applied = outcome(h, "change_apply", {**h.apply_args(prepared), "compile": compile, "save": compile, "includeDetails": True})
            if error:
                if h.unresolved_admissions():
                    h.reconcile_admission("release the failed " + label)
                restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
                return {"outcome": "failedAtApply", "error": {k: error.get(k) for k in ("code", "message")}, "restored": restored["state"],
                        "progress": [r for r in ((error.get("details") or {}).get("readbacks") or []) if r.get("role") == "technology-copy-progress"]}
            return {"outcome": "applied", "applied": applied}
        return h.stage("apply " + label, run)

    @staticmethod
    def readback(applied):
        rows = [r for r in applied["readbacks"] if r.get("role") == "technology-copy-readback"]
        require(len(rows) == 1, "Expected one technology-copy-readback row")
        return rows[0]["copies"]

    def check_plan(self, prepared, expected_names, requested):
        plan = prepared["preview"]["technologyCopy"]["plan"]["copies"]
        require([c["name"] for c in plan] == expected_names, "Planned names differ: %s" % plan)
        for c in plan:
            if c["name"] in requested:
                require(c["number"] == requested[c["name"]] and c["numberSource"] == "requested", "A requested number was not planned as given: %s" % c)
            else:
                require(c["numberSource"] == "allocated", "An unrequested number is not allocated: %s" % c)
        effects = [e for e in prepared["preview"]["effects"] if "createTechnologyObject" in e]
        require([(e["createTechnologyObject"], e["number"]) for e in effects] == [(c["name"], c["number"]) for c in plan], "The effects do not list each copy's number")
        return plan

    def check_readback(self, plan, copies, connected):
        require([c["name"] for c in copies] == [p["name"] for p in plan], "Readback names differ")
        for planned, copy in zip(plan, copies):
            require(copy["number"] == planned["number"] and copy["autoNumber"] is False, "Readback number differs from the preview: %s %s" % (planned, copy["number"]))
            require(copy["technologyPath"] == planned["technologyPath"], "Readback path differs: %s" % copy["technologyPath"])
            require(copy["driveConnectionPresent"] is connected, "Readback connection state differs: %s" % copy["driveConnectionPresent"])
            require(not copy["parameters"]["mismatches"] and copy["parameters"]["equal"] > 0, "Sampled parameters differ: %s" % copy["parameters"]["mismatches"])
        return [{k: c[k] for k in ("name", "technologyPath", "groupPath", "number", "children", "driveConnectionPresent", "disconnected", "createdAs")}
                | {"parameters": {k: c["parameters"][k] for k in ("compared", "equal", "observedOnly", "mismatches")},
                   "parameterRows": [{k: r.get(k) for k in ("name", "status", "type")} for r in c["parameters"]["rows"]]} for c in copies]

    def restore(self, label, prepared, gone):
        h = self.h
        def run():
            restored = h.tool("change_restore", {"changeId": prepared["changeId"], "previewHash": prepared["previewHash"]})
            require(restored["state"] == "restored", "Restore failed: %s" % restored.get("stages"))
            now = self.inventory()
            require(not any(path[len(self.run.plc):] in [p for p, _ in now] for path in gone), "A copy survived the restore")
            return {"stages": restored["stages"], "project": restored["recoveredProject"]["path"]}
        return h.stage("restore " + label, run)


def fixture(c):
    h, run = c.h, c.run
    run.create("CpAxis", AXIS, {"VirtualAxis.Mode": 1, "Modulo.Enable": True, "Modulo.Length": 720.0})
    cam = run.change("create output cam CpCam under CpAxis", "to_child_create",
                     {"ownerPath": c.to("CpAxis"), "composition": "OutputCams", "name": "CpCam", "typeIdentifier": CAM[0], "version": CAM[1]})
    require(cam["outcome"] == "applied", "CpCam was not created: %s" % cam)
    add_drive(h)
    station = run.base + "ScratchStation"
    drive = run.base + DEVICE
    rows = {**run.items(station), **run.items(drive)}
    controllers = [p for p, row in rows.items() if p.startswith(station + "/") and (row.get("network") or {}).get("ioControllers")]
    connectors = [p for p, row in rows.items() if p.startswith(drive + "/") and (row.get("network") or {}).get("ioConnectors")]
    require(len(controllers) == 1 and len(connectors) == 1, "Expected one CPU IO controller and one drive IO connector: %s %s" % (controllers, connectors))
    node = lambda path: rows[path]["network"]["nodes"][0]["name"]
    for label, path, extra in (("put the CPU on " + SUBNET, controllers[0], {}), ("put the drive on " + SUBNET, connectors[0], {"attributes": {"Address": DRIVE_ADDRESS}})):
        done = run.change(label, "network_configure", {"hardwarePath": path, "nodeName": node(path), "subnetName": SUBNET, **extra}, plc=False)
        require(done["outcome"] == "applied", "%s failed: %s" % (label, done))
    assigned = run.change("assign the drive to " + IO_SYSTEM, "network_io_assign", {"hardwarePath": connectors[0], "connectorIndex": 0,
                          "controllerHardwarePath": controllers[0], "controllerIndex": 0, "createIoSystemName": IO_SYSTEM})
    require(assigned["outcome"] == "applied", "The drive was not assigned: %s" % assigned)
    drives = h.stage("observe the drive for its telegrams", lambda: observe(h, parameterNumbers=[922])["drives"])
    require(len(drives) == 1 and drives[0]["driveObjects"], "Expected one observed G120C with drive objects")
    ref = {"hardwarePath": drives[0]["hardwarePath"], **handle(drives[0]["driveObjects"][0])}
    h.report["driveObject"] = ref
    run.create("CpSpeed", SPEED)
    connected = run.connect("connect CpSpeed actor to the drive's main telegram", c.to("CpSpeed"), "actor", {**ref, "telegramType": "MainTelegram"})
    require(connected["outcome"] == "applied", "CpSpeed was not connected: %s" % connected)


def refusals(c):
    speed = c.to("CpSpeed")
    probe = c.prepare("a probe preview for the source numbers", {"technologyPath": speed, "copies": [{"name": "CpProbe"}]})
    source = probe["preview"]["technologyCopy"]["source"]
    c.h.report["sourceIdentity"] = source
    c.refuse("a copy name a technology object uses", {"technologyPath": speed, "copies": [{"name": "CpAxis"}]}, "ObjectExists")
    c.refuse("a copy name a block uses (the generated MC_Servo OB)", {"technologyPath": speed, "copies": [{"name": "MC_Servo"}]}, "ObjectExists")
    c.refuse("the DB number of the source", {"technologyPath": speed, "copies": [{"name": "CpX", "number": source["number"]}]}, "BlockNumberCollision")
    c.refuse("duplicate copy names", {"technologyPath": speed, "copies": [{"name": "CpX"}, {"name": "cpx"}]}, "InvalidRequest")
    c.refuse("keepDriveConnection without acknowledgement", {"technologyPath": speed, "copies": [{"name": "CpX"}], "keepDriveConnection": True}, "SharedConnectionNotAcknowledged")
    c.refuse("a missing target group", {"technologyPath": speed, "copies": [{"name": "CpX"}], "targetGroupPath": c.to("groups", "CpMissing")}, "GroupNotFound")
    c.refuse("a child into a group", {"technologyPath": c.to("CpAxis", "children", "OutputCams", "CpCam"), "copies": [{"name": "CpX"}],
                                      "targetGroupPath": c.run.plc + "/technology"}, "InvalidRequest")
    c.refuse("an empty copy list", {"technologyPath": speed, "copies": []}, "InvalidRequest")


def connected_copies(c):
    h = c.h
    speed = c.to("CpSpeed")
    names = ["CpSpeed_2", "CpSpeed_3", "CpSpeed_4"]
    requested = {"CpSpeed_2": 301, "CpSpeed_3": 305}
    before = c.inventory()
    prepared = c.prepare("three copies of the connected CpSpeed", {"technologyPath": speed, "copies": [{"name": "CpSpeed_2", "number": 301},
                         {"name": "CpSpeed_3", "number": 305}, {"name": "CpSpeed_4"}]})
    preview = prepared["preview"]["technologyCopy"]
    require(preview["driveConnectionPresent"] is True and any(s["role"] == "actor" for s in preview["connectedSlots"]), "The preview does not show the drive connection")
    plan = c.check_plan(prepared, names, requested)
    result = c.apply("three copies of the connected CpSpeed", prepared, compile=False)
    if result["outcome"] != "applied":
        h.report["boundaries"]["connected copies"] = result
        raise AssertionError("The connected copies failed: %s" % result)
    copies = Copy.readback(result["applied"])
    rows = c.check_readback(plan, copies, False)
    def independent():
        observed = {}
        for copy in plan:
            actor = c.run.slot(copy["technologyPath"], "actor")
            require(actor.get("isConnected") is False, "technology_read shows %s's actor connected: %s" % (copy["name"], actor))
            observed[copy["name"]] = {"actor": actor}
        source_actor = c.run.slot(speed, "actor")
        require(source_actor.get("isConnected") is True, "The source lost its connection")
        return {"copies": observed, "sourceActor": source_actor}
    reads = h.stage("technology_read shows every copy disconnected and the source connected", independent)
    h.report["copies"]["connected"] = {"changeId": prepared["changeId"], "plan": plan, "readback": rows, "technologyRead": reads,
                                       "stages": result["applied"]["stages"], "warnings": prepared["preview"]["warnings"]}
    h.report["copies"]["connected"]["restore"] = c.restore("the connected copies", prepared, [p["technologyPath"] for p in plan])
    require(c.inventory() == before, "The restored project differs from before the copies")


def shared_connection(c):
    """keepDriveConnection with acknowledgement: record what V21 does, then restore."""
    h = c.h
    prepared = c.prepare("a copy keeping the drive connection", {"technologyPath": c.to("CpSpeed"), "copies": [{"name": "CpShared"}],
                         "keepDriveConnection": True, "acknowledgeSharedDriveConnection": True})
    require(any("keepDriveConnection" in w for w in prepared["preview"]["warnings"]), "The preview does not warn about the shared connection")
    result = c.apply("a copy keeping the drive connection", prepared, compile=False)
    record = {"changeId": prepared["changeId"], "outcome": result["outcome"]}
    if result["outcome"] == "applied":
        copy = Copy.readback(result["applied"])[0]
        record["copyConnected"] = copy["driveConnectionPresent"]
        record["actor"] = h.stage("read the kept actor connection", lambda: c.run.slot(copy["technologyPath"], "actor"))
        record["restore"] = c.restore("the shared-connection copy", prepared, [copy["technologyPath"]])
    else:
        record["error"] = result["error"]
        h.report["boundaries"]["keepDriveConnection"] = result
    h.report["copies"]["sharedConnection"] = record


def grouped_copies(c):
    h = c.h
    axis = c.to("CpAxis")
    group = c.run.plc + "/technology/groups/CpLine"
    prepared = c.prepare("two copies of CpAxis into the new group CpLine", {"technologyPath": axis, "targetGroupPath": group, "createTargetGroup": True,
                         "copies": [{"name": "CpAxis_2"}, {"name": "CpAxis_3", "number": 320}]})
    require(any("createTechnologyGroup" in e for e in prepared["preview"]["effects"]), "The preview does not list the group creation")
    plan = c.check_plan(prepared, ["CpAxis_2", "CpAxis_3"], {"CpAxis_3": 320})
    require(all(len(p.get("children") or []) == 1 for p in plan), "Each copy must plan a number for the copied output cam")
    result = c.apply("two copies of CpAxis into CpLine", prepared, compile=True)
    if result["outcome"] != "applied":
        h.report["boundaries"]["grouped copies"] = result
        raise AssertionError("The grouped copies failed: %s" % result)
    copies = Copy.readback(result["applied"])
    rows = c.check_readback(plan, copies, False)
    for planned, copy in zip(plan, copies):
        require(copy["groupPath"] == group, "A copy is not in CpLine: %s" % copy["groupPath"])
        require([child["number"] for child in copy["children"]] == [child["number"] for child in planned["children"]], "A copied child's number differs from the plan")
    def independent():
        inventory = c.inventory()
        observed = {}
        source = {p["name"]: p.get("value") for p in c.read(axis, "Modulo")["parameters"]}
        for copy in plan:
            relative = copy["technologyPath"][len(c.run.plc):]
            require((relative, AXIS[0]) in inventory, "technology_read does not list %s" % copy["technologyPath"])
            children = [p for p, t in inventory if p.startswith(relative + "/children/OutputCams/") and t == CAM[0]]
            require(len(children) == 1, "technology_read lists %d output cams under %s" % (len(children), copy["technologyPath"]))
            values = {p["name"]: p.get("value") for p in c.read(copy["technologyPath"], "Modulo")["parameters"]}
            require(values == source and values.get("Modulo.Length") == 720.0, "Modulo parameters differ: %s %s" % (values, source))
            observed[copy["name"]] = {"children": children, "modulo": values}
        return observed
    reads = h.stage("technology_read lists the grouped copies with their output cams and Modulo parameters", independent)
    compile_receipt = result["applied"].get("compile") or {}
    h.report["copies"]["grouped"] = {"changeId": prepared["changeId"], "plan": plan, "readback": rows, "technologyRead": reads, "stages": result["applied"]["stages"],
                                     "compile": {k: compile_receipt.get(k) for k in ("errorCount", "warningCount", "compilerSucceeded")}}


def child_copy(c):
    h = c.h
    cam = c.to("CpAxis", "children", "OutputCams", "CpCam")
    prepared = c.prepare("a copy of the output cam CpCam inside CpAxis", {"technologyPath": cam, "copies": [{"name": "CpCamCopy"}]})
    plan = c.check_plan(prepared, ["CpCamCopy"], {})
    require(plan[0]["technologyPath"] == c.to("CpAxis", "children", "OutputCams", "CpCamCopy"), "The child copy is not planned under CpAxis")
    result = c.apply("a copy of CpCam inside CpAxis as CpCamCopy", prepared, compile=True)
    if result["outcome"] != "applied":
        h.report["boundaries"]["child copy"] = result
        h.report["copies"]["child"] = {"outcome": result["outcome"], "error": result["error"]}
        return
    rows = c.check_readback(plan, Copy.readback(result["applied"]), False)
    h.stage("technology_read lists CpCamCopy under CpAxis", lambda: require(c.listed(plan[0]["technologyPath"], CAM[0]), "CpCamCopy is not listed") or True)
    h.report["copies"]["child"] = {"changeId": prepared["changeId"], "plan": plan, "readback": rows, "stages": result["applied"]["stages"]}


def replace_existing(c):
    h = c.h
    target = c.run.plc + "/technology/groups/CpLine"
    c.refuse("an existing copy name without replaceExisting", {"technologyPath": c.to("CpAxis"), "targetGroupPath": target, "copies": [{"name": "CpAxis_3"}]}, "ObjectExists")
    prepared = c.prepare("CpAxis over CpAxis_3 with replaceExisting", {"technologyPath": c.to("CpAxis"), "targetGroupPath": target,
                         "copies": [{"name": "CpAxis_3", "number": 320}], "replaceExisting": True})
    replaces = prepared["preview"]["technologyCopy"]["plan"]["replaces"]
    require([r["technologyPath"] for r in replaces] == [target + "/CpAxis_3"], "The preview does not list the replaced object: %s" % replaces)
    plan = prepared["preview"]["technologyCopy"]["plan"]["copies"]
    result = c.apply("CpAxis over CpAxis_3", prepared, compile=True)
    if result["outcome"] != "applied":
        h.report["boundaries"]["replaceExisting"] = result
        raise AssertionError("replaceExisting failed: %s" % result)
    rows = c.check_readback(plan, Copy.readback(result["applied"]), False)
    h.report["copies"]["replaceExisting"] = {"changeId": prepared["changeId"], "replaces": replaces, "plan": plan, "readback": rows, "stages": result["applied"]["stages"]}


def interruption(c):
    """Terminate the exact worker once the journal shows the first copy verified; a fresh Host reconciles once."""
    h = c.h
    speed = c.to("CpSpeed")
    before = c.inventory()
    prepared = c.prepare("three copies of CpSpeed to interrupt", {"technologyPath": speed, "copies": [{"name": "CpInt_1"}, {"name": "CpInt_2"}, {"name": "CpInt_3"}]})
    journal = Path(prepared["journalPath"])
    tia = h.tool("tia_session_status")["processId"]
    workers = [int(r["ProcessId"]) for r in children(h.client.process.pid) if r.get("ExecutablePath") and Path(r["ExecutablePath"]).resolve() == h.args.worker.resolve()]
    require(len(workers) == 1, "Expected exactly one native worker under the Host: %s" % workers)
    require(alive(tia), "The owned TIA process is not running")
    record = h.report["interruption"]
    record.update(changeId=prepared["changeId"], workerPid=workers[0], tiaPid=tia, planned=prepared["preview"]["technologyCopy"]["plan"]["copies"])
    h.report["mutations"].append({"kind": "to_copy", "changeId": prepared["changeId"], "state": "dispatching-to-interrupt"})
    client = h.client
    client.sequence += 1
    client._send({"jsonrpc": "2.0", "id": client.sequence, "method": "tools/call", "params": {"name": "change_apply", "arguments": {
        **h.apply_args(prepared), "compile": False, "save": False}}})

    def reached():
        current = read_json(journal) or {}
        require(current.get("state") not in ("applied", "recovery_required"), "The apply ended before the interruption: %s" % current.get("state"))
        return "technology_copy_0_verified" in (current.get("stages") or [])
    started = time.monotonic()
    h.stage("wait until the journal shows the first copy verified", lambda: wait_until(reached, "The journal never showed the first copy", 900, 0.005) and True)
    terminate_owned_test_worker(workers[0], h.args.worker)
    record["terminatedAfterSeconds"] = round(time.monotonic() - started, 3)
    if alive(tia):
        image = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-Process -Id %d).Path" % tia], capture_output=True, text=True, check=True).stdout.strip()
        require(image.lower().endswith("siemens.automation.portal.exe"), "The owned TIA process image is unexpected: %s" % image)
        terminate_owned_test_worker(tia, Path(image))
        record["tiaTerminated"] = True
    final = read_json(journal)
    progress = [r for r in final.get("readbacks") or [] if r.get("role") == "technology-copy-progress"]
    require(len(progress) == 1, "The journal holds no technology-copy-progress row")
    states = [row["state"] for row in progress[0]["copies"]]
    record.update(journalState=final.get("state"), journalStages=final.get("stages"), progress=progress[0], copyStates=states,
                  recoveryArchive=final.get("recoveryArchive"), recoveryArchiveSha256=final.get("recoveryArchiveSha256"))
    require(final.get("state") == "applying" and states[0] == "completed", "The journal must show an applying change with copy 0 completed: %s %s" % (final.get("state"), states))
    require((progress[0].get("masterCopy") or {}).get("state") == "created", "The progress row must show the master copy still created at the kill")
    created = ["technology_copy_%d_created" % i in final["stages"] for i in range(3)]
    require(all(created[i] == (states[i] not in ("pending", "dispatching")) for i in range(3)), "Journal stages and copy states disagree: %s %s" % (created, states))
    h.report["mutations"][-1]["state"] = "interrupted"
    h.persist()
    # A fresh Host and owned TIA reconcile the admission once (never saved after the checkpoint: released, project unchanged).
    h.connect()
    h.owned_portal("to reconcile the interrupted copy")
    record["reconcile"] = h.reconcile_admission("reconcile the interrupted copy")
    require(not h.unresolved_admissions(), "An admission is still unresolved after reconciliation")
    require(read_json(journal) == final, "Reconciliation changed the change journal")
    h.tool("tia_detach")
    # Another fresh Host and owned TIA retrieve the checkpoint archive by its hash: no copy, the fixture intact.
    h.connect()
    h.owned_portal("to retrieve the checkpoint")
    def retrieve():
        retrieved = h.tool("project_retrieve", {"archivePath": final["recoveryArchive"], "expectedSha256": final["recoveryArchiveSha256"]})
        plcs = h.tool("project_inventory", {"maxItems": 1000})["plcs"]
        require(len(plcs) == 1, "Expected one PLC in the retrieved project")
        c.run.plc = plcs[0]["path"]
        now = c.inventory()
        require(now == before, "The retrieved checkpoint differs from the state before the copy: %s" % sorted(set(now) ^ set(before)))
        return {"retrieved": retrieved, "technologyObjects": now}
    record["checkpoint"] = h.stage("the retrieved checkpoint holds no copy", retrieve)


def body(h):
    c = Copy(h)
    c.run.plc = h.owned_scratch("technology copy")
    c.run.base = "/projects/%s/devices/" % h.tool("tia_session_status")["projects"][0]["name"]
    h.report["boundaries"] = {}
    fixture(c)
    refusals(c)
    connected_copies(c)
    shared_connection(c)
    grouped_copies(c)
    child_copy(c)
    replace_existing(c)
    interruption(c)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, required=True)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--run-native", action="store_true")
    args = parser.parse_args()
    args.runner = __file__
    Harness(args, "tc_", "#355 to_copy in one owned scratch CPU 1511-1 PN with a SINAMICS G120C PN", LIMITATIONS, []).run(body)
