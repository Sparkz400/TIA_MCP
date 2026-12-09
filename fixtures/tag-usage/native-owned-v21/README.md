# Owned native V21 exports for memory writers

These ten XML files are byte-identical native `WithDefaults` block exports (`block_export`) from an owned scratch project
created with `tia_create_scratch` on 2026-12-08, using TIA Portal V21 Update 3. They hold authored scratch symbols only,
no customer content. `manifest.json` records each file's block, kind, language, original export file name, length and
SHA-256. `tags.json` holds the tag tables `software_inspect` (`include: "tags"`, `compact: true`) returned for the same
PLC, without the response envelope.

They back the offline tests of `plc_tag_usage` with `scope: "memory"` in
`tests/TiaMcp.Inventory.Tests/MemoryWriterChecks.cs`.

| Block | Language | Writes |
|---|---|---|
| `MwErr` | global DB | `Bit : Array[0..1023] of Bool`, `Wd : Array[0..15] of Word`, `Station : Array[1..4] of "MwStation"` (`Alarm`, `Count`), `Value`, `Total` |
| `MwSclConst` | SCL FC | sets and resets `Bit[610]` and `Bit[611]` by constant index; `Station[2].Alarm`; `Bit[800]` as the output of `MwInc`, whose `IN_OUT` gets `Value`; `MwCountDb(Io := Total)`; the M tags `MwFlag`, `MwByte` and an absolute `%M10.1`, which V21 turned into the tag `Tag__639323201480535511` |
| `MwSclIndex` | SCL FB | `Bit[#i]` in a `FOR` loop (variable index); the whole `Station[2]`; `MOVE_BLK(COUNT := 5, OUT => Bit[620])`; `Wd[3].%X4 := TRUE`; the multi-instance `#Inner(Io := Total)`; `MwWord` |
| `MwLadSet` | LAD FC | set coil on `Bit[700]`, coil on `Bit[611]`, coil on `MwFlag`, `MOVE` into `Wd[3]`, a call of `MwInc` with `Value` on its `IN_OUT` and `Bit[801]` on its output, set coil on `Bit[#Idx]` |
| `MwLadSet2` | LAD FC | set coil on `Bit[700]` |
| `MwFbdReset` | FBD FC | reset box on `Bit[700]`, assignment box on `Bit[612]` |
| `MwFbdSr` | FBD FC | `SR` box on `Bit[900]` |
| `MwInc` | SCL FC | output `Done`, `IN_OUT` `Io` |
| `MwCount`, `MwCountDb` | SCL FB and its instance DB | `IN_OUT` `Io` |

The tag table `MwTags` holds `MwFlag` (`%M10.0`), `MwWord` (`%MW12`) and `MwByte` (`%MB13`), so `MwByte` lies inside
`MwWord`.

Expected findings: `Bit[611]`, `Station[2].Alarm`, `Wd[3].%X4`, `MwFlag` and `MwByte` are certain conflicts;
`Bit[700]` (two set coils, one reset box) is a latch; `Bit[610]` and `Bit[612]` conflict with the variable-index loop
(possible); `Value` and `Total` are written only through `IN_OUT` (review, possible).

The LAD and FBD blocks were imported from hand-written SimaticML with `block_import_xml` and compiled without errors;
the files here are TIA's own export of the compiled blocks, not the imported documents.
