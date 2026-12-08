"""Qualify openness_installations (issue #363) on this machine: a Host-only run against the real registry and files.

Starts the Host with --no-native-workers in four configurations (default, a missing --api-dir, the V20 monolith
directory with --tia-version 21, and --tia-version 19) and compares every answer with independent reads: Python winreg
in both registry views (only the PublicAPI subtrees of version-named keys below the Openness root; AllowList and
Whitelist are never opened), PowerShell's AssemblyName.GetAssemblyName and FileVersionInfo for each listed assembly,
Get-Process for running TIA processes, and the Host's own loaded modules and child processes (no Siemens assembly
loaded, no worker started). Writes <artifacts>/openness-installations/qualification.json. Windows only.
"""
import argparse
import json
import os
import pathlib
import subprocess
import sys
import winreg

from smoke_mcp import Client

ROOT_KEY = r"SOFTWARE\Siemens\Automation\Openness"
VIEWS = {"Registry64": winreg.KEY_WOW64_64KEY, "Registry32": winreg.KEY_WOW64_32KEY}
KEPT = ("PortalVersion", "EngineeringVersion", "AssemblyVersion", "PublicKeyToken")


def version_name(name):
    parts = name.split(".")
    return 1 <= len(parts) <= 4 and all(part.isdigit() for part in parts)


def subkeys(key):
    names, index = [], 0
    while True:
        try:
            names.append(winreg.EnumKey(key, index))
        except OSError:
            return names
        index += 1


def kept_values(key):
    values, index = {}, 0
    while True:
        try:
            name, value, _ = winreg.EnumValue(key, index)
        except OSError:
            return values
        index += 1
        if name in KEPT or name.lower() == "siemens.engineering" or name.lower().startswith("siemens.engineering."):
            values[name] = str(value)


def registry_rows():
    """(tiaVersion, apiVersion, framework) -> {views, family, sentinel path, assemblyVersion} from both registry views."""
    rows = {}
    for view, flag in VIEWS.items():
        try:
            root = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, ROOT_KEY, 0, winreg.KEY_READ | flag)
        except OSError:
            continue
        for tia in filter(version_name, subkeys(root)):
            try:
                public = winreg.OpenKey(root, tia + r"\PublicAPI")
            except OSError:
                continue
            for api in filter(version_name, subkeys(public)):
                api_key = winreg.OpenKey(public, api)
                candidates = [(None, kept_values(api_key))] + [(fw, kept_values(winreg.OpenKey(api_key, fw))) for fw in subkeys(api_key)]
                for framework, values in candidates:
                    lowered = {k.lower(): v for k, v in values.items()}
                    family = "modular" if "siemens.engineering.base" in lowered else "monolith" if "siemens.engineering" in lowered else None
                    if family is None:
                        continue
                    sentinel = lowered["siemens.engineering.base" if family == "modular" else "siemens.engineering"]
                    row = rows.setdefault((tia, api, framework), {"views": [], "family": family, "sentinel": sentinel,
                                                                   "assemblyVersion": values.get("AssemblyVersion")})
                    row["views"].append(view)
    return rows


def powershell(script):
    out = subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", script], capture_output=True, text=True, timeout=120)
    if out.returncode != 0:
        raise RuntimeError(out.stderr)
    return json.loads(out.stdout) if out.stdout.strip() else None


def assembly_facts(paths):
    """Independent assembly and file versions, read in a separate PowerShell process (GetAssemblyName does not load)."""
    listing = ",".join("'" + p.replace("'", "''") + "'" for p in paths)
    script = ("@(" + listing + ") | ForEach-Object { $n = [System.Reflection.AssemblyName]::GetAssemblyName($_); "
              "[pscustomobject]@{ path = $_; assemblyVersion = $n.Version.ToString(); fileVersion = (Get-Item -LiteralPath $_).VersionInfo.FileVersion; "
              "token = (($n.GetPublicKeyToken() | ForEach-Object { $_.ToString('x2') }) -join '') } } | ConvertTo-Json -Depth 3 -AsArray")
    return {row["path"].lower(): row for row in powershell(script)}


def portal_processes():
    rows = powershell("@(Get-Process -Name 'Siemens.Automation.Portal' -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }) | ConvertTo-Json -AsArray")
    return set(rows or [])


def host_footprint(pid):
    script = ("$p = Get-Process -Id %d; $m = @($p.Modules | Where-Object { $_.ModuleName -like 'Siemens*' } | ForEach-Object { $_.ModuleName }); "
              "$c = @(Get-CimInstance Win32_Process -Filter 'ParentProcessId=%d' | Where-Object { $_.Name -ne 'conhost.exe' } | ForEach-Object { $_.Name }); "
              "[pscustomobject]@{ siemensModules = $m; children = $c } | ConvertTo-Json -Depth 3") % (pid, pid)
    return powershell(script)


class Run:
    def __init__(self, host, worker, output):
        self.host, self.worker, self.output = host, worker, output
        self.steps, self.tool_calls, self.failures = [], [], []

    def check(self, name, condition, detail=None):
        self.steps.append({"name": name, "passed": bool(condition), "detail": detail})
        print(("PASS " if condition else "FAIL ") + name + ("" if condition else ": " + json.dumps(detail, default=str)[:600]))
        if not condition:
            self.failures.append(name)

    def host_call(self, label, extra):
        arguments = ["--no-native-workers", "--toolsets", "core", "--artifacts", str(self.output / ("artifacts-" + label))]
        if self.worker and "--tia-version" not in extra:
            arguments += ["--worker", str(self.worker)]
        client = Client(self.host, 60, arguments + extra)
        try:
            client.request("initialize", {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "qualify-openness-installations", "version": "1"}})
            client.notify("notifications/initialized")
            report = client.tool("openness_installations")
            identity = client.tool("host_build_identity")
            footprint = host_footprint(client.process.pid)
        finally:
            receipt = client.close()
            self.tool_calls += receipt["toolCalls"]
        (self.output / (label + ".json")).write_text(json.dumps({"arguments": extra, "report": report, "hostBuildIdentity": identity,
                                                                 "footprint": footprint, "close": receipt}, indent=2), encoding="utf-8")
        self.check(label + ": the Host loaded no Siemens assembly and started no child process",
                   not footprint["siemensModules"] and not footprint["children"] and not receipt["workerExits"], footprint)
        self.check(label + ": the report states its read-only scope", report["scope"]["siemensAssembliesLoaded"] is False
                   and report["scope"]["tiaStartedOrAttached"] is False and sorted(report["scope"]["registryViewsRead"]) == ["Registry32", "Registry64"], report["scope"])
        configuration = report["hostConfiguration"]
        mirror = identity.get("opennessConfiguration") or {}
        self.check(label + ": host_build_identity reports the same configuration check",
                   all(mirror.get(key) == configuration.get(key) for key in ("tiaVersion", "apiDirectory", "apiDirectorySource", "family", "valid", "reasonCode")),
                   {"identity": mirror, "report": {k: configuration.get(k) for k in mirror}})
        return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", required=True, type=pathlib.Path)
    parser.add_argument("--worker", type=pathlib.Path, help="Worker path passed to the Host (only its existence is checked).")
    parser.add_argument("--artifacts", required=True, type=pathlib.Path)
    parser.add_argument("--run-native", action="store_true", help="Accepted for symmetry with the native qualifiers; this run is Host-only.")
    args = parser.parse_args()
    if os.name != "nt":
        raise SystemExit("Windows only.")
    output = args.artifacts / "openness-installations"
    output.mkdir(parents=True, exist_ok=True)
    run = Run(args.host, args.worker, output)

    expected = registry_rows()
    portal_before = portal_processes()
    default = run.host_call("default", [])
    portal_after = portal_processes()

    rows = {(r["tiaVersion"], r["apiVersion"], r.get("framework")): r for r in default["installations"]}
    run.check("default: the rows equal the independent winreg read of both views (tiaVersion, apiVersion, framework)",
              set(rows) == set(expected), {"tool": sorted(map(str, rows)), "winreg": sorted(map(str, expected))})
    for key, row in sorted(rows.items(), key=lambda item: str(item[0])):
        independent = expected.get(key)
        if independent is None:
            continue
        name = "default: %s API %s%s" % (key[0], key[1], " " + key[2] if key[2] else "")
        run.check(name + " has the registry views, family and directory winreg shows",
                  sorted(row["registryViews"]) == sorted(independent["views"]) and row["registryFamily"] == independent["family"]
                  and os.path.normcase(row["apiDirectory"]) == os.path.normcase(os.path.dirname(independent["sentinel"])),
                  {"tool": [row["registryViews"], row["registryFamily"], row["apiDirectory"]], "winreg": independent})
        run.check(name + " is a compatibility API exactly when its major differs from the TIA major",
                  row["compatibilityApi"] == (key[1].split(".")[0] != key[0].split(".")[0]), row["compatibilityApi"])
        files = [os.path.join(row["apiDirectory"], f["fileName"]) for f in row["assemblies"] if not f.get("error")]
        if files:
            facts = assembly_facts(files)
            mismatches = [f for f in row["assemblies"] if not f.get("error") and (
                facts[os.path.join(row["apiDirectory"], f["fileName"]).lower()]["assemblyVersion"] != f["assemblyVersion"]
                or facts[os.path.join(row["apiDirectory"], f["fileName"]).lower()]["fileVersion"] != f["fileVersion"]
                or facts[os.path.join(row["apiDirectory"], f["fileName"]).lower()]["token"] != (f["publicKeyToken"] or ""))]
            run.check(name + ": %d assemblies match PowerShell's assembly version, file version and token" % len(files), not mismatches, mismatches)
            disk = sorted(p.name.lower() for p in pathlib.Path(row["apiDirectory"]).glob("Siemens.Engineering*.dll"))
            run.check(name + ": the assembly list equals the directory listing", disk == sorted(f["fileName"].lower() for f in row["assemblies"]),
                      {"disk": disk, "tool": [f["fileName"] for f in row["assemblies"]]})
    v21 = [r for r in default["installations"] if r["tiaVersion"].startswith("21.") and r["family"] == "modular"]
    configuration = default["hostConfiguration"]
    run.check("default: --tia-version 21 resolves the registered V21 net48 directory and is valid",
              v21 and configuration["valid"] is True and configuration["apiDirectorySource"] == "registry" and configuration["family"] == "modular"
              and os.path.normcase(configuration["apiDirectory"]) == os.path.normcase(v21[0]["apiDirectory"]), configuration)
    seen = {p["processId"] for p in default["processes"]}
    run.check("default: the process rows lie between the TIA processes Get-Process saw before and after",
              portal_before & portal_after <= seen <= portal_before | portal_after, {"tool": sorted(seen), "before": sorted(portal_before), "after": sorted(portal_after)})
    for process in default["processes"]:
        run.check("default: TIA process %d names its installation root and matching installations" % process["processId"],
                  process["installationRoot"] and (process["matchesDiscoveredApi"] is True) == bool(process["matchingInstallations"])
                  and all(process["major"] == int(m.split(".")[0]) for m in process["matchingInstallations"]), process)

    missing = str(output / "no-such-api-directory")
    bogus = run.host_call("missing-api-dir", ["--api-dir", missing])["hostConfiguration"]
    run.check("missing --api-dir: invalid with ApiDirectoryMissing and the V21 directory suggested",
              bogus["valid"] is False and bogus["reasonCode"] == "ApiDirectoryMissing" and bogus["apiDirectorySource"] == "explicit"
              and v21 and any(os.path.normcase(s) == os.path.normcase(v21[0]["apiDirectory"]) for s in bogus["suggestedApiDirectories"]), bogus)

    v20 = [r for r in default["installations"] if r["tiaVersion"].startswith("20.") and r["apiVersion"].startswith("20.") and r["directoryExists"]]
    if v20:
        mismatch = run.host_call("v20-dir-for-v21", ["--api-dir", v20[0]["apiDirectory"]])["hostConfiguration"]
        run.check("V20 monolith directory with --tia-version 21: invalid with FamilyMismatch, the V21 directory suggested",
                  mismatch["valid"] is False and mismatch["reasonCode"] == "FamilyMismatch" and mismatch["family"] == "monolith"
                  and v21 and any(os.path.normcase(s) == os.path.normcase(v21[0]["apiDirectory"]) for s in mismatch["suggestedApiDirectories"]), mismatch)
    else:
        run.check("V20 monolith directory with --tia-version 21 (no V20 installation registered: skipped)", True, None)

    v19 = run.host_call("tia-version-19", ["--tia-version", "19"])["hostConfiguration"]
    native19 = [r for r in default["installations"] if r["tiaVersion"].startswith("19.")]
    compat19 = [r["apiDirectory"] for r in default["installations"] if r["apiVersion"].startswith("19.") and r["compatibilityApi"]]
    run.check("--tia-version 19: expects the monolith; valid exactly when a TIA V19 installation is registered; compatibility APIs not suggested",
              v19["expectedFamily"] == "monolith" and v19["valid"] == bool(native19)
              and not any(os.path.normcase(s) == os.path.normcase(c) for s in v19["suggestedApiDirectories"] for c in compat19), v19)

    report = {"schemaVersion": "openness-installations-qualification.v1", "completed": not run.failures, "status": "passed" if not run.failures else "failed",
              "host": str(args.host), "worker": str(args.worker) if args.worker else None, "steps": run.steps, "toolCalls": run.tool_calls,
              "failures": run.failures, "registryRowsIndependent": len(expected)}
    (output / "qualification.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(("PASSED" if not run.failures else "FAILED") + " %d checks, %d failed; %s" % (len(run.steps), len(run.failures), output / "qualification.json"))
    return 0 if not run.failures else 1


if __name__ == "__main__":
    sys.exit(main())
