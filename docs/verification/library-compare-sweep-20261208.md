# Reference-library sweep (`library_compare_sweep`) — 8/9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.library.compare-sweep.20261208`](../../evidence/local.library.compare-sweep.20261208.json) | `qualify_library_compare_sweep.py` | passed (attempt 4) |

Issue #365 adds `library_compare_sweep`: one registered reference library compared against many
project and library files in one bounded run, with a retained report
([library guide](../guides/library-management.md#sweep-a-reference-library-across-files)).

## Fixture

Owned scratch projects and libraries created by the runner on TIA Portal V21, each with one CPU
and the PLC data types in [`fixtures/libraries/sweep`](../../fixtures/libraries/sweep):

| Input | Content |
| --- | --- |
| Reference R2 | `TiaMcpSweepInner` 1.0.0 and 1.1.0 (default), `TiaMcpSweepOuter` 1.0.0 requiring Inner 1.0.0, `TiaMcpSweepExtra` 1.0.0, one block master copy |
| Generation one R1 (`.al21`) and its archive G1 (`.zal21`) | As R2 before Inner 1.1.0 |
| Authoring project A | Inner 1.0.0, Outer, Extra |
| Editor project E | Inner 1.0.0 and 1.1.0 (default) only |
| Consumer project B | Outer and Inner 1.0.0 from G1, plus a local type `TiaMcpSweepLocal` |
| Failing files | a corrupt `.ap21`, an `.ap20`, an `.als21`, a missing path |

## Result

In an empty owned Portal, one call with seven explicit inputs and a folder resolved ten inputs and
finished in 11.2 s:

- A, E, B, R1, R2 and G1 compared, each from an owned working copy that was closed and deleted.
- Type rows came out as the fixture predicts. Inner is `referenceNewer` in A, B, R1 and G1 and
  `equal` in E. Extra is `missingInInput` in E and B. The local type is `missingInReference` in B.
  R2 is `equal` throughout.
- The outdated dependency was found in A, B, R1 and G1: Outer 1.0.0 requires Inner 1.0.0 while the
  reference default is 1.1.0. E has no dependent type and no finding.
- Master copies: `missingInInput` with the reference's content descriptions in A and B, and
  `descriptionsEqual` in R1, R2 and G1.
- The four failing files became rows and the sweep continued: `InputNotFound`, `InputOpenFailed`
  (with TIA's native message), `UpgradeRequired` and `UnsupportedInput`. The aggregate named each
  one, and the run was `complete`.
- `report.json` (43,666 bytes) and `report.csv` (29,113 bytes) matched the sha256 and size
  returned. Every row section was paged seven rows at a time.
- The content hashes of every source folder and of the archive were unchanged.
- The compare rows of every compared input equalled a direct `library_compare` (left = reference)
  on the same pair. The libraries were opened with `library_open`; B, A and E with `project_open`.
- With B open as the primary project, a second sweep read B in place and left it open; its rows
  equalled those from its working copy. In that sweep A failed with `PrimaryProjectOpen`, and a
  library input still compared.

## Secondary projects cannot be compared

The first design opened each project with `ProjectOpenMode.Secondary`. In attempt 2 both project
inputs failed with `EngineeringTargetInvocationException`:

```text
Error when calling method 'CompareToLibrary' of type 'Siemens.Engineering.Library.UserGlobalLibrary'.
The operation is not permitted in a read-only context.
```

A probe that called the input's own `ProjectLibrary.CompareToLibrary(reference)` instead failed the
same way ("... of type 'Siemens.Engineering.Library.ProjectLibrary' ..."). This happened even with
no other project open. The same probe showed that the existing `library_compare` refuses a project
opened with `project_open readOnly` (`ReadOnlyProject`).

The sweep therefore copies each project's saved folder into an owned working copy, as
`project_open_copy` does for a read-only source, and opens that copy as the primary project. It
compares the library, closes the copy without saving and deletes it. The cost:

- The project folder is copied once per input.
- Project inputs need a Portal with no primary project open.

## Attempts

| Attempt | Report | Outcome |
| --- | --- | --- |
| 1 | `C:\lq\365\sw_338aefb9` | Fixture authoring failed: editing Inner in a PLC that also held Outer left Outer inconsistent (`CompileFailed`). The runner was changed to edit Inner in a separate project. |
| 2 | `C:\lq\365\sw_8e813cc0` | The fixture was complete. The sweep ran, and both secondary projects failed with the refusal above. |
| Probes | `C:\lq\365\pr_*` | The reversed call failed the same way; the working-copy route compared both projects. |
| 3 | `C:\lq\365\sw_4af55c0e` | The owned TIA was killed by an external process during fixture authoring ("TIA Portal cannot be accessed because it has either been killed or is no longer running"). |
| 4 | `C:\lq\365\sw_8a3e4e8d` | Passed. |

## Not covered natively

- UMAC-protected, multiuser and other-Portal-locked projects.
- Libraries with uninstalled products, and large projects.
- The time budget, a lost worker and row truncation (offline tests only; see [TODO](../TODO.md)).
