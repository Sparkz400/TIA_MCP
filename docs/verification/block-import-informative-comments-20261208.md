# Comments of Informative OB members through `block_import_xml` (8 December 2026)

A field `block_import_xml` of a LAD OB with one SCL network applied, compiled and saved. Its `block-import-content` readback
was still `equal: false`, with this first difference:

`/SW.Blocks.OB/AttributeList[0]/Interface[5]/Sections[0]/Section[0]/Member[0]: 1 child elements supplied, 0 exported`

The supplied XML gave the two Informative input members `Initial_Call` and `Remanence` their usual comments. The re-export
had no comments on them. The only signal in the summary was `readbackVerified: notRecorded`, whose reason covered both
a difference and a refused export.

This record covers the native check on an owned scratch. The resulting rule and milestone change are in the
[guide](../guides/engineering-workflows.md#block-import-content-readback).

## Setup

- TIA Portal V21 Update 3 (German installation), one owned headless instance from `tia_start`, and a new scratch project
  from `tia_create_scratch` with a CPU 1511-1 PN V4.1. The user's own TIA instance was neither attached nor touched.
- The scratch's `Main` (OB1) comes from an SCL source that declares no interface. TIA still exported `Initial_Call` and
  `Remanence` with `Informative="true"` and the comments "Initial call of this OB" and "=True, if remanent data are
  available". TIA writes these texts itself when it creates the OB.
- The Host was the installed release bundle 0.9.0 (`sourceCommit` `287d96c0`, `host_build_identity`). This run
  therefore shows how TIA behaves; the milestone and rule changes built afterwards are covered by offline tests only.

## Runs

Each run was a `block_import_xml` with `compile: true`, so TIA imported it with `ImportOptions.Override`, compiled
and saved it, and the worker read it back.

| Run | Supplied | Re-export after compile |
|---|---|---|
| 1 | The unchanged scratch export of `Main` (SCL OB): both Informative comments with TIA's own texts | No comment on either Informative member; nothing else differs |
| 2 | `Main` again: `Initial_Call` comment changed, `Remanence` unchanged, an added Temp member `probeTemp` with a comment | No comment on either Informative member; `probeTemp` keeps its comment |
| 3 | A new OB `ProbeLadOb` (number 123, language LAD, one SCL network): `Initial_Call` with TIA's text, `Remanence` changed, `probeTemp` with a comment | Same as run 2 |

Each run compiled without errors and reported `readbackVerified: notRecorded`. Each first difference was the one shown
above: `Sections[0]/Section[0]/Member[0]` is `Initial_Call`.

The pairs of runs 1 and 3 are kept as fixtures in
[`fixtures/block-import-readback`](../../fixtures/block-import-readback/README.md).

## Result

The import drops the comment of an Informative interface member, whatever its text. This held for an existing OB
and a new one, and for SCL and LAD. The comment of an ordinary member survives the same import.

The comments are system-provided: TIA wrote them for an OB whose source declared nothing. The readback now ignores
them, as it already ignored empty multilingual texts. The block row names the members whose supplied comment the import
did not keep (`informativeCommentsNotKept`). With this rule, both fixture pairs compare equal. An ordinary member's
comment that is lost or changed is still a difference (`EngineeringSourcesTests.ImportedBlockReadbackIgnoresInformativeMemberComments`).

## Public API

The installed `Siemens.Engineering.Step7` documentation (PublicAPI V21, net48) has no typed comment property on
`Siemens.Engineering.SW.Blocks.Interface.Member`. It has `Name` and `Parent`, plus the generic `GetAttribute`,
`SetAttribute` and `GetAttributeInfos`. It does not say how an OB's `PlcBlockInterface` is reached.

Whether a member exposes a writable comment attribute, and whether the TIA editor can set or restore an Informative
member's comment, was not checked: the run used a headless instance. This is not filed as an Openness gap, because the
editor half is unproven. The open check is listed in the [TODO](../TODO.md#block-import-readback-of-an-ob-8-december).
