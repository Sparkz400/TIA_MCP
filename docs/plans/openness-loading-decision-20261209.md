# Decision record: Openness assembly loading for the V21 worker — 9 December 2026 (#374)

**Status:** proposed; maintainer decision pending
([TODO](../TODO.md#decisions-for-the-maintainer)).

**Recommendation:** keep the status quo (option 1). Do not adopt Siemens' Openness reference packages or the
Openness resolver package now; measure V21.1 when it is installed and decide again then.

Measurements: [spike record](../verification/openness-resolver-spike-20261209.md).

## Context

The V21 worker (`src/TiaMcp.Openness.V21`) references eight `Siemens.Engineering.*` facades by `HintPath` into
`$(TiaApiDirectory)` (default `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48`) with
`Private=false`, and the `CheckTiaApi` target stops the build with one clear message when the Base facade is missing.
At run time `Program.Main` reads the API directory from the registered `Siemens.Engineering.Base` value
(`HKLM\SOFTWARE\Siemens\Automation\Openness\21.0\PublicAPI\21.0.0.0\net48`; `--api-dir` overrides it,
[first native startup](../verification/first-native-startup-20261023.md#attempt-04--registry-api-path-no---api-dir)),
checks that its Base is major 21 and installs an `AppDomain.AssemblyResolve` handler before any Siemens type is touched.
The Host's `openness_installations` and `host_build_identity` (`opennessConfiguration`) predict that directory with the same registry rule
(`OpennessInstallations.WorkerDefaultApiDirectory`).

Siemens support article 109815895 recommends `Siemens.Collaboration.Net.TiaPortal.Packages.Openness` (plus the
Startdrive and Add-In variants) for references and `Siemens.Collaboration.Net.TiaPortal.Openness.Resolver` for loading.
The question was whether that model is more robust, in particular when TIA Portal V21.1 is installed.

## Options

1. **Status quo:** `HintPath` references, `CheckTiaApi`, the registry default and `--api-dir`.
2. **Resolver only:** keep the `HintPath` references and replace the registry probing and the `Siemens.Engineering`
   branch of the handler with `Api.Global.Openness().Initialize(...)`.
3. **Full package model:** the reference packages for compile references and the resolver for loading.

## What the spike measured

- **The reference packages contain no Siemens assembly.** They are MSBuild targets that find the installation through
  `TiaPortalLocation` or the same registry value the worker reads, and reference every DLL in `PublicAPI\V21\net48`.
  On this machine that gave the 15 installed facades instead of the 8 the worker names. The Startdrive package ships
  the identical targets file, so it adds nothing for V21. No V21 Add-In package exists (latest 20.0).
- **Without TIA the reference packages do not fail early.** They print one message and leave the compiler to report
  thousands of missing types; with no installation found the wildcard falls back to `\*.dll` on the current drive.
  Option 3 would need its own `CheckTiaApi` against `$(SiemensEngineeringDirectory)` (measured to work).
- **The resolver binds exact assembly versions.** In fresh processes it loaded 21.0.0.0 and refused 21.1.0.0,
  21.0.1.0, 22.0.0.0 and 20.0.0.0, with and without `tiaMajorVersion: 21`. It looks in more places than the worker
  (every registered PublicAPI folder, running Portal processes, `TiaPortalLocation`), but it does not negotiate
  versions. The worker's handler is looser than assumed: `ReferenceMatchesDefinition` on .NET Framework compares only
  the simple name, so it hands any requested version the installed facade.
- **Startup order is the same rule in both models.** A Siemens type touched before `Initialize` fails with
  FileNotFoundException; `Initialize` costs 2–5 ms.
- **All three variants started natively.** Through the Host each started an owned V21, created and compiled a scratch
  project, read it and closed it (53.6 s, 53.5 s and 48.5 s, one run each). A harness that references only the
  packages did the same through the raw API.
- **Offline and CI builds are unchanged in kind.** A warm package cache restores without network in every variant; a
  cold one fails in every variant (`Newtonsoft.Json` already needs nuget.org). The resolver adds 13 packages to the
  worker's restore graph. `Test-WorkerCompile.ps1` passes for option 2 unchanged; option 3 needs the script to empty
  `SiemensEngineeringDirectory` as well.

## Licence and bundling

All four packages carry the same `LICENSE_NuGet.org.md` and require licence acceptance. As written:

- Source code they contain or generate is MIT-licensed (section 2). The reference packages are such source (MSBuild
  targets), so using them in a build is unproblematic, and they bundle nothing.
- Object code (section 3.1) gets a "royalty-free, non-exclusive, non-sublicensable and non-transferable right to use",
  for developing and testing software for Siemens products. Section 1.1 adds that, unless the MIT part grants it,
  "You shall not decompile, translate, extract, modify or distribute the Software".
- The resolver and its five `Siemens.Collaboration.Net*` dependencies are object code. The source repositories named in
  their nuspec files are not public (404 on 9 December), so the MIT part cannot be used for them.

Options 2 and 3 copy six `Siemens.Collaboration.Net*.dll` into the worker output, and `scripts/Package.ps1` copies that
output into every bundle. That conflicts with the licence text above, with the README statement that Siemens
assemblies "are not redistributed", and with `Package.ps1` itself, which rejects any bundle that contains a
`Siemens.*.dll`.

**Policy (unchanged):** no Siemens assembly is redistributed. That covers the `Siemens.Engineering*` facades and the
`Siemens.Collaboration.Net*` helper libraries alike. Changing it needs written redistribution permission from Siemens
or a published source licence for the resolver; the maintainer decides.

## Decision

Recommended: **option 1**.

| | Option 1 | Option 2 | Option 3 |
| --- | --- | --- | --- |
| Native V21 start, scratch project | passed | passed | passed |
| Version tolerance | any `Siemens.Engineering.*` version is accepted by name; Base must be major 21 | exact version only, but more places searched | as option 2 |
| Fails early without TIA | yes (`CheckTiaApi`) | yes | only with a rewritten check |
| Compile references | 8 named facades | 8 named facades | all 15 facades in the folder |
| Packages added to the worker | 0 | 13 | 15 |
| Bundle | no Siemens DLL | 6 Siemens DLLs, rejected by `Package.ps1` and the licence | as option 2 |
| `--api-dir` | authoritative | needs a custom `engineeringAssemblySelector`; the default picks the newest candidate from every source | as option 2 |
| Host predicts the worker's directory | yes, same registry rule in .NET 10 | no: the resolver is net48-only and also searches running processes | as option 2 |

Options 2 and 3 give no measured robustness gain on V21.0, cannot be bundled under the current licence and policy,
and weaken `--api-dir` and the Host's `opennessConfiguration` report. A references-only variant of option 3 (reference packages
without the resolver) bundles nothing, but it trades eight explicit references and the `TiaApiDirectory` property for
a folder wildcard and `TiaPortalLocation`, and gains nothing measurable.

## V21.x tolerance

Open: V21.1 is not installed on the workstation. These questions settle it, in this order:

1. Where V21.1 registers its API: still `Openness\21.0\PublicAPI\21.0.0.0\net48`, or a new key such as `21.1\...`?
   `openness_installations` lists every key and its directory.
2. Which assembly and file versions its facades have: still 21.0.0.0 (the resolver README expects an app built for
   V21 to run on V21.1 this way), or 21.1.0.0?
3. Whether the unchanged worker starts against it: `tia_start` and `tia_create_scratch` with and without `--api-dir`.

If the facades stay 21.0.0.0 under the 21.0 key, the status quo works unchanged. If only the key or folder moves,
`--api-dir` (`openness_installations` suggests the directory) covers it, and the worker's default can learn the new key. If the
assembly version moves to 21.1.0.0, the worker's handler already loads it by name; whether the 21.0-compiled worker
then binds every member is what the native run must show. The resolver would refuse that case unless the selector or
the references changed.

## Consequences

- **V21 worker and Host:** no change; `--api-dir` and `--tia-version` keep their meaning, and the worker keeps
  installing its handler before any Siemens type loads.
- **V19 adapter:** not affected by any option. Resolver 2.x supports V21 and later only (its README sends earlier
  versions to 1.x), and the V19 adapter keeps its monolith `Siemens.Engineering` 19.0.0.0 reference and own handler.
- **CI:** no change. Had option 2 been adopted, the "Worker compile without Siemens" job would have passed unchanged and
  restored the Siemens packages from nuget.org; option 3 would have needed a `Test-WorkerCompile.ps1` change.
- **Packaging:** no change; the `Siemens.*.dll` guard in `Package.ps1` stays.
- **Build and setup steps:** unchanged ([Getting Started](../wiki/Getting-Started.md) needs no edit).

## If option 2 is chosen later

1. Obtain redistribution rights for the resolver and its dependencies, or build it from a published source licence.
   Then add their licence notices under `third-party/`, narrow the `Package.ps1` guard to exactly those files, and
   update the README, Architecture and FAQ statements.
2. In `Program.Main`, replace `InstalledApiDirectory` and the `Siemens.Engineering` branch of `ResolveSiemens` with
   `Initialize(installationDirectory, selector, null, 21)` in a `NoInlining` method that runs before `Run`. The selector
   must pick the candidate under `--api-dir` when one is given. Keep the simulator branch of the handler.
3. Set the session's API directory from `FindSiemensEngineeringAssembly(21.0.0.0)`; `CapturedStorage`, `HmiReferences`
   and `HardwareServiceProbe` read files from it.
4. Keep `CheckTiaApi`. Make `OpennessInstallations.WorkerDefaultApiDirectory` say that the worker's choice can differ
   from the registry rule.
5. Add tests that a missing installation and a mismatched version fail with the resolver's message.
