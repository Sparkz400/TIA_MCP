# Openness NuGet packages and assembly resolver: spike — 9 December 2026 (#374)

Measurements behind the [Openness loading decision](../plans/openness-loading-decision-20261209.md).
Workstation: TIA Portal V21 Upd3 (Startdrive V21, STEP 7 Safety V21), .NET SDK 10.0.401, Windows 11.
The spike ran in a scratch copy of the repository at `6fc1ee28` under `C:\lq\374\`, never in the
repository itself. Only owned headless TIA instances and owned scratch projects were used.

## Packages

Restored from nuget.org on 9 December (the latest versions; nuget.org has no V21 Add-In package):

| Package | Version | Content |
| --- | --- | --- |
| `Siemens.Collaboration.Net.TiaPortal.Packages.Openness` | 21.0.1765349347 | MSBuild `.props`/`.targets` only, no DLL |
| `Siemens.Collaboration.Net.TiaPortal.Packages.Openness.Startdrive` | 21.0.1765351488 | the same `ReferenceSiemensEngineeringAssemblies.targets`, byte for byte |
| `Siemens.Collaboration.Net.TiaPortal.Packages.OpennessAddIn` | 20.0.1744191010 | targets for the V20 `PublicAPI\V20.AddIn` folder; no V21 version exists |
| `Siemens.Collaboration.Net.TiaPortal.Openness.Resolver` | 2.0.1765367256 | `lib\net48` resolver DLL, assembly 2.0.0.0, not strong-named |

The resolver depends on `Siemens.Collaboration.Net.OperatingSystem.Windows` 3.0.1725521661, which brings
`Siemens.Collaboration.Net`, `.CoreExtensions`, `.Logging`, `.Windows.Authentication` (all 3.0.1725521661),
`Microsoft.VisualBasic` 10.3.0, `System.CodeDom` 8.0.0, `System.DirectoryServices` 8.0.0, `System.Management` 8.0.0,
`System.IO.FileSystem.AccessControl` 5.0.0, `System.Security.AccessControl` 6.0.0 and
`System.Security.Principal.Windows` 5.0.0. The V21 worker's restore graph grows from 1 package (Newtonsoft.Json)
to 14 with the resolver and 16 with both reference packages. Its build output gains six `Siemens.Collaboration.Net*.dll`
(911 KB) and four `System.*.dll`; no `Siemens.Engineering*.dll` is copied.

Every package declares `requireLicenseAcceptance` and the same `LICENSE_NuGet.org.md` ("Royalty-free Software provided
by Siemens on sharing platforms"). The nuspec repository URLs (`tia-portal-applications/tia-portal-openness-assembly-resolver`
and `.../tia-portal-openness-packages`) answered 404 on 9 December, so no source code of the resolver is published. The
licence terms are summarised in the [decision](../plans/openness-loading-decision-20261209.md#licence-and-bundling).

## How the reference packages resolve on this machine

`ReferenceSiemensEngineeringAssemblies.targets` derives the major and minor version from its package folder name
(`21.0`), then:

1. uses the MSBuild property or environment variable `TiaPortalLocation` if it names an existing directory;
2. otherwise reads `Siemens.Engineering.Base` under `HKLM\SOFTWARE\Siemens\Automation\Openness\21.0\PublicAPI\21.0.0.0\net48`
   (64-bit view, then 32-bit), with `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Base.dll`
   as default, and sets `TiaPortalLocation` four levels above it;
3. references every `*.dll` in `$(TiaPortalLocation)\PublicAPI\V21\net48` with `Private` = `$(SiemensEngineeringCopyLocal)`
   (default `false`).

Here the registry value resolved to `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48`; the build
printed "Resolve Siemens.Engineering assemblies for TIA Portal V21.0 from ...". All 15 facades of that folder were
referenced (the worker today names 8): `AddIn.Base`, `AddIn.Permissions`, `AddIn.Safety`, `AddIn.Step7`,
`AddIn.Utilities`, `Base`, `Safety`, `SafetyValidation`, `Startdrive`, `Step7`, `TeamcenterGateway`, `TestSuite`, `WinCC`,
`WinCC.Extension`, `WinCCUnified`. With both reference packages each facade appeared 4 times in `@(Reference)`; MSBuild
de-duplicated them without a warning. All facades are assembly version 21.0.0.0; file versions are 2100.0.121.1
(Startdrive 2100.0.2300.2, WinCC* 2100.300.4.1, TestSuite 21.0.0.0).

Without an installation (simulated with `-p:OpennessBuildPackageMajorVersion=99`, so neither the registry value nor the
default path exists) the targets print "Unable to locate TIA Portal installation from registry" and add no reference
from the installation; with an empty `SiemensEngineeringDirectory` the wildcard becomes `\*.dll`, the root of the
current drive. The build then fails in the compiler with thousands of CS0246/CS0234, not with one clear message. A
replacement for the worker's `CheckTiaApi` target that tests `$(SiemensEngineeringDirectory)\Siemens.Engineering.Base.dll`
restored the clear early error.

## Builds

| Variant (scratch copy) | Debug build of the V21 worker | `Test-WorkerCompile.ps1` (no Siemens) |
| --- | --- | --- |
| 1 status quo (`HintPath`) | 9.0 s, passes | PASS: CS0234 ×5, CS0246 ×1675 |
| 2 resolver package added, `HintPath` kept | 10.7 s, passes | PASS: CS0234 ×643, CS0246 ×1037 |
| 3 reference packages + resolver, `HintPath` removed | 8.7 s, passes | not runnable unchanged (see below) |

Variant 2 shifts errors from CS0246 to CS0234 because `using Siemens.Collaboration.Net;` makes the `Siemens` namespace
known. Variant 3 no longer reads `TiaApiDirectory`, so the script's empty API directory does not remove its
references on a workstation; with the script's overrides plus no installation (the simulation above) only CS0234 and
CS0246 remained, so the check would pass once the script also empties `SiemensEngineeringDirectory`.

Offline restore: with the packages already in the repository's `.packages` folder, `dotnet restore --source <empty
folder>` succeeded for variant 2 (147 ms). Into an empty package folder it failed with NU1101 for
`Newtonsoft.Json` (also the status quo) and for the resolver. Offline builds therefore work exactly as today once the
cache is filled; the CI cache key (`**/*.csproj` hash) changes once.

## Runtime resolution

A net48 x64 harness that references only the packages (`Packages.Openness` + resolver; named `TiaMcp.Openness.V21.exe`
so the Debug AllowList grant applies) requested `Siemens.Engineering.Base` with `Assembly.Load` in a fresh process
per request:

| Requested version | Resolver 2.0, `Initialize()` | Resolver 2.0, `Initialize(tiaMajorVersion: 21)` | Worker's handler today |
| --- | --- | --- | --- |
| 21.0.0.0 | loaded from the registered `net48` folder | same | same |
| 21.1.0.0, 21.0.1.0, 22.0.0.0, 20.0.0.0 | FileNotFoundException | FileNotFoundException | returns the installed 21.0.0.0 |
| `Siemens.Engineering` 19.0.0.0 | FileNotFoundException | FileNotFoundException | not handled (returns null) |

- The resolver binds only the exact assembly version that was requested. Within one process a later request for
  another version was answered with the already loaded 21.0.0.0, so each case needs its own process.
- The worker's `ResolveSiemens` uses `AssemblyName.ReferenceMatchesDefinition`, which on .NET Framework 4.8 compares
  only the simple name: it hands any requested `Siemens.Engineering.*` version the installed file, and the CLR accepts
  it. The only version guard is `Program.Main`'s check that the installed Base is major 21.
- Startup order: touching `Siemens.Engineering.TiaPortal` before `Initialize` failed with FileNotFoundException;
  after it the same call succeeded. This is the rule the worker already follows (`Run` is `NoInlining`).
- Cost: `Initialize` 2–5 ms; the first `FindSiemensEngineeringAssembly(21.0.0.0)` another 33–39 ms.
- A bumped file version could not be simulated: it needs a modified Siemens binary, and copied facades fail by
  design (the Base facade checks that `..\..\..\bin` is a TIA installation).

## Native smoke

| Run | Binary | Steps | Result |
| --- | --- | --- | --- |
| NuGet-only harness | scratch harness, `Initialize()` | own headless V21 (15.1 s), `Projects.Create`, CPU 1511-1 PN V2.9, `Project.Close`, dispose | passed, 37.7 s; Base loaded from the registered `net48` folder |
| Worker, status quo | worktree Debug build, SHA-256 `29dc7559891a…` | Host: `tia_capabilities`, `tia_start`, `tia_create_scratch` (compile 0 errors), `project_inventory`, `project_close`, detach | passed, 53.6 s, Host exit 0, owned TIA exited |
| Worker, variant 2 | scratch build, `14ee496b5cf8…` | same | passed, 53.5 s, Host exit 0, owned TIA exited |
| Worker, variant 3 | scratch build, `17bb6299efae…` | same | passed, 48.5 s, Host exit 0, owned TIA exited |

One run each; the differences are within TIA start-up variation. The raw reports, the harness source and the
resolver log are in the local evidence store `artifacts/evidence/spike374-openness-resolver-20261209/`:

| File | SHA-256 |
| --- | --- |
| `status-quo.qualification.json` | `e6130a799d2904db6a906aff80f7eeb399d1bc0bf8b6c038079bbeb2f9a2feff` |
| `option2-resolver.qualification.json` | `bf3fb42f621de8cbf707af8e3807c5dab4179640421df55d0c8c282ae45183e9` |
| `option3-packages.qualification.json` | `a530100a6c983b16f4c0e264ab9e902bcb38b910f3992fb8089d2e856be2ed5d` |
| `nuget-only-harness-smoke.log` | `83973fab0551ce2fe5468bb1cf994cd349211d80fe223839399df8bbe015f871` |
| `resolver-init.log` | `dbf0606da3f198beaa00af9a5d0c24eba88a37a85ef3ff97d768eccc0bc52416` |

No curated `evidence/*.json` summary was written: the binaries were scratch builds that are not part of any commit.

## Not measured

- TIA Portal V21.1 is not installed. Its registry key, installation folder and facade assembly and file versions are
  unknown, so the V21.x tolerance of either model is open ([decision](../plans/openness-loading-decision-20261209.md#v21x-tolerance)).
- Repeated runs for timing statistics, and a prepared change through variants 2 and 3.
