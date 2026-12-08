# Block import content readback: native pairs

Two `block_import_xml` round trips on an owned scratch project (TIA Portal V21 Update 3, CPU 1511-1 PN V4.1),
8 December 2026. Each `*.supplied.xml` is the document the change imported (`requested.xml`). Each `*.exported.xml`
is the worker's re-export after the compile (`after-import-0.xml`, without `DocumentInfo`). The exported files and
`ob-main-scl.supplied.xml` (TIA's own export of `Main`) are byte for byte as TIA wrote them; `ob-lad-probe.supplied.xml`
was derived from that export by text edits.

| Pair | Block | Supplied | SHA-256 supplied / exported |
|---|---|---|---|
| `ob-main-scl` | `Main` (OB1, SCL) | The scratch's own export, unchanged | `f001c1f9…ddcc07` / `2a655a09…7b4cb8` |
| `ob-lad-probe` | `ProbeLadOb` (OB123, LAD with one SCL network) | Derived from that export: language LAD, a changed `Remanence` comment, a Temp member `probeTemp` with a comment | `15e385b7…515e86` / `a606255b…bb2609` |

In both pairs TIA kept no comment on the Informative members `Initial_Call` and `Remanence`, and kept the comment on
`probeTemp`. `EngineeringSourcesTests.ImportedBlockReadbackIgnoresInformativeMemberComments` reads these files.
The [record](../../docs/verification/block-import-informative-comments-20261208.md) has the runs.
