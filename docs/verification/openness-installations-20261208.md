# Openness installation discovery on this workstation — 2026-12-08

`openness_installations` (issue #363) passed a Host-only run against the real registry, files and processes of the
development workstation, with the Debug Host built from `2e418ee` and `--no-native-workers`.
Evidence: `local.hostonly.openness-installations.20261208` (40 checks).

## What passed

[`qualify_openness_installations.py`](../../scripts/qualify_openness_installations.py) started the Host four times and
compared every answer with reads made outside the Host:

1. **Rows.** The five installation rows (TIA V20 key `20.0` with PublicAPI 17, 18, 19 and 20, monolithic; TIA V21 key
   `21.0` with `PublicAPI\21.0.0.0\net48`, modular) equal Python `winreg` reads of both registry views, with the same views
   per row (V20 in both, V21 in Registry64 only, which the report warns about), family and API directory. Only the
   PublicAPI subtrees of version-named keys were read; AllowList and Whitelist were not opened.
2. **Assemblies.** For every row the listed `Siemens.Engineering*.dll` equal the directory listing, and their assembly
   version, file version and public key token equal PowerShell's `AssemblyName.GetAssemblyName` and `FileVersionInfo`
   (2 assemblies per V20 API, 15 for V21). APIs 17 to 19 under `20.0` are marked `compatibilityApi`.
3. **Configuration check.** The default Host (`--tia-version 21`, no `--api-dir`) resolves the registered V21 `net48`
   directory (source `registry`) and is valid. A missing `--api-dir` gives `ApiDirectoryMissing`, the V20
   `PublicAPI\V20` directory with `--tia-version 21` gives `FamilyMismatch` (monolith), and both suggest the V21
   directory. `--tia-version 19` expects the monolith and is invalid on this machine (`ApiDirectoryMissing` for the
   setup default `Portal V19\PublicAPI\V19`; no TIA V19 installed); the V19 compatibility API of V20 is not suggested. `host_build_identity` reported the same check every time.
4. **Processes.** Two running V21 Portals (sessions of other runs, only read) were listed with installation root,
   major 21 and the matching `21.0/21.0.0.0/net48` installation, within what `Get-Process` saw before and after the call.
5. **Footprint.** In every configuration the Host had loaded no `Siemens*` module, started no child process and no
   worker.

## Fix found by the run

The first run reported the Portal's major as 2100: its file version is `2100.0.121.1`. The Portal major is now read
as the file version major divided by 100 (`2e418ee`), and the fixture uses that form.

## Limits

- Host-only: no worker, TIA call, Openness call or project.
- One workstation layout; no TIA V19 installation, V22, or non-default installation path.
- `mode` stayed `unknown` for both Portals (no main window visible to this session); `withUserInterface` was not observed.
