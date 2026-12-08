# Reserved words in SCL sources — 8 December 2026

On a field project a UDT member `Counter`, written unquoted, made TIA's generate-from-source fail during a
`type_source_upsert` apply. The change ended `recovery_required`, the temporary `TiaMcp_<changeId>` external source
stayed in the project, and TIA had to be restarted. Quoting the member (`"Counter"`) fixed it. This record holds the
evidence behind the offline pre-flight that now refuses such sources at prepare (`SclReservedIdentifier`,
[guide](../guides/engineering-workflows.md#reserved-words-in-scl-sources)): which words TIA refuses in which position,
and a native check that the refusal comes before any project change.

All runs used an owned headless TIA Portal V21.0 Upd3 (German installation) started by the worktree's Debug Host
(`tia_start`) and a fresh scratch project from `tia_create_scratch` (CPU 1511-1 PN, firmware V4.1). No user project was
opened or changed. Raw artifacts stay under `artifacts/rw2`, `artifacts/rw3` and `artifacts/rw4` and are not committed.

## Candidates

The words probed come from the TIA Portal V21 help (en-US), listed with their topics in
[`candidates.json`](../../fixtures/scl-reserved-words/candidates.json):

- `keywords` (374): the table "Overview of keywords and reserved identifiers" of the topic "Keywords and reserved
  identifiers", including the single letters the table uses as alphabetical headings.
- `addresses` (51): the table "Overview of reserved address identifiers" of the same topic (`MW0`, `T0`, `DB1`, ...).
- `dataTypes` (97): the upper-case names of "Overview of the valid data types", minus those already listed.
- `extras` (49): words added for this probe, by reason: declaration words the table lacks (`STRUCT`, `ARRAY`, ...),
  address-shaped names with other numbers (`T1`, `MW10`), instruction names (`TOF`, `R_TRIG`), case variants and
  common member names (`counter`, `Timer`, `Name`, `Step`, `Max`), and neutral controls (`Value`, `Speed`, `Counter1`).

567 distinct words in all; case variants are probes of their own.

## Method

`scripts/probe_scl_reserved_words.py --mode probe` drives the native helper
(`scripts/native/TagImportFixture`, mode `scl-probe`; it is in the Openness AllowList). For each probe it writes one
SCL file, creates an external source, calls `GenerateBlocksFromSource`, records the result, lists the blocks and types
that appeared (with their members from an XML export), then deletes them and the source and checks that no external
source is left. Controls and matrix rows also compile the PLC software.

- **Controls** (must hold, or the run stops): an unquoted UDT member `Counter` fails; `"Counter"` and `Value` generate
  and compile with the member present.
- **Matrix:** ten words in every position below plus eight source shapes, generated and compiled.
- **Sweep:** every candidate in the nine declaration positions, generate only. A word is refused in a position when
  `GenerateBlocksFromSource` throws or creates nothing; for a TYPE or block name also when the object created has
  another name.

Positions (each source is in the script): `udt-member`, `db-member`, `fb-input` (`VAR_INPUT`), `fb-static` (`VAR`),
`fc-temp` (`VAR_TEMP`), `fc-constant` (`VAR CONSTANT`), `struct-in-var` (a `Struct` member inside `VAR_TEMP`),
`type-name` (`TYPE w`), `block-name` (`FUNCTION w : Void`); and, matrix only, `code-local` (`#w := 1;`),
`code-member` (`#s.w := 1;`), `call-parameter` (`"Callee"(w := 1);`) and `db-start-value` (`w := 5;` after `BEGIN`),
each with the name declared quoted. Run `rw3` added `fb-name`, `db-name` and `ob-name` to the sweep and the start-value
and bare-reference variants to the matrix.

## Controls and matrix

The controls held: unquoted `Counter` failed with
`Ze 000003: Syntaxfehler: Der eingegebene Wert "Counter" ist ungültig.` (TIA counts lines from 0; the member is on the
fourth line), `"Counter"` and `Value` generated and compiled.

`GEN` = generate failed (the apply failure of the field case), `CMP` = generated, then the compile failed, `pass` =
generated and compiled with the name present.

| Position | Counter | Timer | Name | Time | Step | Max | T1 | MW0 | IF | Value |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| seven member and variable positions | GEN | GEN | GEN | GEN | pass | pass | pass | pass | pass | pass |
| `type-name` | GEN | GEN | GEN | GEN | pass | pass | GEN | GEN | pass | pass |
| `block-name` | GEN | GEN | GEN | GEN | pass | pass | GEN | GEN | pass | pass |
| `db-start-value` | GEN | GEN | GEN | GEN | pass | pass | pass | pass | pass | pass |
| `code-local` | pass | pass | pass | pass | pass | pass | pass | pass | pass | pass |
| `code-member` | pass | pass | pass | pass | pass | pass | pass | pass | CMP | pass |
| `call-parameter` | pass | pass | pass | pass | pass | pass | pass | pass | CMP | pass |
| `code-bare` (rw3) | CMP | CMP | pass | CMP | pass | CMP | pass | pass | CMP | pass |
| `db-start-value-path` (rw3) | GEN | GEN | GEN | GEN | pass | pass | pass | pass | pass | pass |
| `db-start-value-array` (rw3) | GEN | GEN | GEN | GEN | pass | pass | pass | pass | pass | pass |
| `idb-start-value` (rw3) | GEN | GEN | GEN | GEN | pass | pass | pass | pass | pass | pass |
| `db-start-value-member` (rw3) | pass | pass | pass | pass | pass | pass | pass | pass | pass | pass |

The seven member and variable positions agreed for every matrix word. The `rw3` rows add `code-bare` (`w := 1;`
without `#`), start values as a path (`w.a := 5;`), an array element (`w[1] := 5;`), a later path segment
(`s.w := 5;`) and an instance DB's start value (`w := 5;` below `"RwFb"`). `#s.IF`, `(IF := 1)` and the bare
references generate and then fail to compile ("Invalid tag definition", "Invalid expression 'IF := 1'", "A constant
is not permitted here"); a compile failure is an ordinary failed change that rolls back, not the generate failure this
pre-flight prevents, so it is not checked.

Shapes, with `Counter` and with a neutral name:

| Shape | Result |
| --- | --- |
| `a, Counter : Int;` (name list) | GEN |
| `Counter { ExternalAccessible := 'False'} : Int;` | GEN |
| the same with `"Counter"` | pass |
| `counter : Int;` (lower case) | GEN |
| `Counter : Array[0..1] of Int;` | GEN |
| `GOTO Counter; Counter: ;` (jump label) | pass |
| `a, b : Int;`, `GOTO Skip; Skip: ;` | pass |

## Sweep

Run `rw2` swept the 567 words through the nine declaration positions (5,103 probes, generate only);
run `rw3` swept them through four more: `db-start-value`, `fb-name` (`FUNCTION_BLOCK w`), `db-name` (`DATA_BLOCK w`)
and `ob-name` (`ORGANIZATION_BLOCK w`). [`refused.json`](../../fixtures/scl-reserved-words/refused.json) lists the
refused words per position.

**Member and variable names.** The seven member and variable positions agreed for every word. TIA refused 100
probes: 92 words regardless of case (`Counter`, `counter` and `COUNTER` are three probes) plus `FB1` and `FB10`:

- declaration and block words: `AT`, `AUTHOR`, `BEGIN`, `CODE_VERSION1`, `COMM_BLOCK`, `CONSTANT`, `DATA_BLOCK`, `DB`,
  `DB_SPECIFIC`, `END_CONST`, the `END_*` of every declaration, `FAMILY`, `FB`, `FC`, `FUNCTION`, `FUNCTION_BLOCK`,
  `KNOW_HOW_PROTECT`, `NAME`, `NAMESPACE`, `NETWORK`, `NON_RETAIN`, `OB`, `OF`, `ORGANIZATION_BLOCK`, `READ_ONLY`, `REF`,
  `REF_TO`, `RETAIN`, `SDB`, `SFC`, `STANDARD`, `STRUCT`, `ARRAY`, `SYSTEM_FUNCTION`, `SYSTEM_FUNCTION_BLOCK`, `THIS`,
  `TITLE`, `TYPE`, `UNLINKED`, `VAR`, `VAR_INPUT`, `VAR_IN_OUT`, `VAR_OUTPUT`, `VAR_TEMP`, `VERSION`;
- the classic data types: `ANY`, `BLOCK_DB`, `BLOCK_FB`, `BLOCK_FC`, `BLOCK_SDB`, `BOOL`, `BYTE`, `CHAR`, `COUNTER`,
  `DATE`, `DATE_AND_TIME`, `DINT`, `DT`, `DWORD`, `INT`, `LINT`, `LREAL`, `LWORD`, `POINTER`, `REAL`, `S5TIME`, `SINT`,
  `STRING`, `TIME`, `TIMER`, `TIME_OF_DAY`, `TOD`, `UDINT`, `UINT`, `ULINT`, `USINT`, `VOID`, `WCHAR`, `WORD`, `WSTRING`;
- the literals `TRUE`, `FALSE` and `NULL`, and function block numbers (`FB1`, `FB10`; `FC1`, `DB1`, `OB1` pass).

TIA accepted as member names every other word, among them words the help table lists: statement keywords (`IF`,
`FOR`, `CASE`, `WHILE`, `RETURN`, `REGION`, `GOTO`), operators (`AND`, `OR`, `MOD`, `NOT`), functions (`MAX`, `MIN`,
`ABS`, `SQRT`, `LEN`), the newer types (`LTIME`, `LTOD`, `LDT`, `DTL`, `VARIANT`, `IEC_TIMER`, `DB_ANY`), STL
instructions, address identifiers and addresses (`A`, `L`, `T`, `MW`, `IB`, `MW0`, `T1`, `DB1`), `VAR_STAT`, and the
neutral controls.

**TYPE and block names.** `TYPE w` refused 213 probes and `FUNCTION w : Void` 214. Both refuse the member words
(except `TYPE TITLE`, which TIA accepts) and further:

- STL instructions and status bits: `A`, `AD`, `AW`, `B`, `BR`, `C`, `CALL`, `D`, `L`, `NOP`, `O`, `ON`, `OS`, `OV`,
  `P`, `R`, `S`, `STW`, `T`, `UO`, `W`, `X`, `AR1`, `AR2`, `DBLG`, `DBNO`, `DILG`, `DINO`;
- the functions `ABS`, `ACOS`, `ASIN`, `ATAN`, `COS`, `LN`, `SIN`, `SQRT`, `TAN`, `TRUNC`, and `CONST`, `MOD`, `NOT`,
  `SFB`, `UDT`;
- address identifiers: `I`, `IB`, `ID`, `IW`, `Q`, `QB`, `QD`, `QW`, `M`, `MB`, `MD`, `MW`, `LB`, `LD`, `LW`, `PIB`,
  `PID`, `PIW`, `PQB`, `PQD`, `PQW`, `DBB`, `DBD`, `DBW`, `DBX`, `DI`, `DIB`, `DID`, `DIW`, `DIX`;
- addresses and block numbers: `I0`, `Q0`, `M0`, `IB0`, `MW0`, `MW10`, `QW0`, `LD0`, `PIW0`, `PQB0`, `DB1`, `DB10`,
  `DBW0`, `DI1`, `DIB0`, `T0`, `T1`, `C0`, `C1`, `OB1`, `SDB1`, `SFB1`, `SFC1`; `FC1` only as a TYPE name and
  `UDT1` only as a FUNCTION name, where TIA creates the object of that number instead.

`FUNCTION FC : Void` created a block `FC65535` and `FUNCTION SFC1 : Void` a block `FC1`: generated, but under another
name, which `source_upsert` would then miss among its expected blocks. Both count as refused.

The German mnemonics (`EB0`, `EW0`, `AB0`, `AW0`, `PEB0`, `PAB0`, `Z0`, `Z1`) and `PB0`, `PW0`, `PD0` passed in every
position: the scratch project uses the international mnemonics. A project with German mnemonics was not probed.

**Other block kinds and start values (`rw3`).** `FUNCTION_BLOCK w`, `DATA_BLOCK w` and `ORGANIZATION_BLOCK w` refused
the FUNCTION list with these differences:

- every declaration accepts its own kind's number: `TYPE UDT1`, `FUNCTION FC1`, `FUNCTION_BLOCK FB1` and `FB10`,
  `DATA_BLOCK DB1` and `DB10`, `ORGANIZATION_BLOCK OB1`; `FC1` is refused for every kind except FUNCTION;
- `TITLE` is refused only as a FUNCTION name;
- a FUNCTION_BLOCK may also be called `FB`, `OB` or `SFB`;
- `ORGANIZATION_BLOCK PRIORITY` is refused ("Die Generierung der Bausteine wurde abgebrochen. Illegal file").

A DB start value refused the member words and `CONST`, `SFB`, `SFB1`, `UDT` and `UDT1`.

TIA's message for a refused name names the word (`Syntaxfehler: Der eingegebene Wert "Counter" ist ungültig.`) or,
for a structure word, the token after it (`END_STRUCT`, `:`), always with a 0-based line number.

## Native refusal check

`scripts/probe_scl_reserved_words.py --mode refusal` runs the worktree's Debug Host and worker (worker SHA-256
`982fee09…`, `host_build_identity` in the report) against a fresh owned scratch and reads the project through the native
helper (`scl-inventory`: `IsModified`, external sources, blocks and types) before and after. Run `rw5`, PASSED:

| Step | Result |
| --- | --- |
| inventory before | `isModified: false`; external sources `TiaMcpFixture`; no types |
| `type_source_upsert` of the field shape (`Position`, `Counter` unquoted on line 5) | `SclReservedIdentifier`, no `changeId`; `identifiers: [{line: 5, word: "Counter", quoted: "\"Counter\"", position: "member"}]` |
| `source_upsert` of an FB with `VAR Timer : Int;` | `SclReservedIdentifier`, no `changeId`; line 5, `Timer`, `variable` |
| `source_upsert` batch: a neutral FC, then that FB | `SclReservedIdentifier` with `details.index: 1`; the whole change refused |
| inventory after the refusals | identical to before: not modified, no new external source, block or type |
| the quoted variants (`"Counter"`, `"Timer"`) | both `applied` with compile and save |

TIA's generated sources of the two applied objects are kept as fixtures
([`RwField.generated.udt`](../../fixtures/scl-reserved-words/RwField.generated.udt),
[`RwFieldFb.generated.scl`](../../fixtures/scl-reserved-words/RwFieldFb.generated.scl)): TIA writes the member as
`"Counter" : Int;` and the reference as `#"Timer" := 1;`, and the corpus test checks that the pre-flight passes them.

The two successful applies each left their temporary `TiaMcp_<changeId>` external source in the project. That is the
current behaviour of every successful `source_upsert` and `type_source_upsert`, unrelated to this check, and is
removed by the separate temporary-source cleanup change. The first run (`rw4`) had the same results and failed only on
the runner's then too strict final assertion about those two sources.

## Titles and header values

The pre-flight reads a `TITLE = <text>` line as free text and skips the values of `AUTHOR`, `FAMILY`, `NAME` and
`VERSION`. Run `rw6` (`--shapes titles`, same Host, helper and scratch setup as above, controls reproduced) generated and
compiled one source per shape:

| Shape | Header or title line | TIA created |
|---|---|---|
| `title-neutral` | `TITLE = Motor block` | FB `RwFb`, member `Speed` |
| `title-keywords` | `TITLE = begin of var struct type function data` | FB `RwFb`, member `Speed` |
| `title-apostrophe` | `TITLE = Counter's block` | FB `RwFb`, member `Speed` |
| `title-code` | `TITLE = VAR_TEMP Counter : Int; END_VAR` | FC `RwFc`, no member `Counter` |
| `title-declaration` | `TITLE = x END_FUNCTION FUNCTION "RwFc2" : Void` | FC `RwFc` only, no `RwFc2` |
| `header-neutral` | `AUTHOR : Me`, `FAMILY : Fam`, `NAME : Nm` | FB `RwFb`, member `Speed` |
| `header-keywords` | `AUTHOR : Var`, `FAMILY : Type`, `NAME : Struct` | FB `RwFb`, member `Speed` |
| `header-reserved` | `AUTHOR : Counter`, `FAMILY : Timer`, `NAME : Begin` | FB `RwFb`, member `Speed` |

Every source generated and compiled consistent. TIA reads a title to the end of its line, so neither keywords, an
apostrophe nor a declaration there count. Header values are texts even when they are reserved words. The scanner
therefore drops the title line in the shared tokenizer, which also keeps a title from adding a block to the
`expectedBlockNames` check, and skips header values. No `TITLE`, `AUTHOR`, `FAMILY` or `NAME` line occurs in the
9,774 SCL, UDT, DB, AWL and s7dcl files of the local artifacts, so these shapes are the only evidence.

## What the pre-flight checks

`SclReservedIdentifiers` (in the engineering worker) reads the source with the same tokenizer as the block-name scan,
which skips `//`, `(* *)` (nested) and `(/* */)` comments, strings and quoted names. A word is a declared name when it
follows a section opener (`VAR`, `VAR_INPUT`, ..., also after `CONSTANT`, `RETAIN`, `NON_RETAIN`, `DB_SPECIFIC`),
`STRUCT`, `;` or `,` inside an open `VAR` section or `STRUCT`, outside brackets, and is followed by `:` (not `:=`) or
`,`, optionally after a `{ ... }` attribute block. Name positions are recognised before structure words, so a member
called `Type` or `Begin` is a name, not a new declaration. The word after `TYPE`, `FUNCTION`, `FUNCTION_BLOCK`,
`DATA_BLOCK` or `ORGANIZATION_BLOCK` is the object's name. Between a DATA_BLOCK's `BEGIN` and `END_DATA_BLOCK` the
word after `BEGIN` or `;` and before `:=`, `.` or `[` is a start value's first segment. Words after `#` or `.` are
references and are never checked; nothing in ( ), [ ] or { } is a name. A `REGION` or `TITLE =` title is free text to the end of its
line, and the value of a header property (`AUTHOR`, `FAMILY`, `NAME`, `VERSION` before the first section) is skipped,
so words such as `type`, `begin` or `var` there neither count as names nor change the scan
([titles and header values](#titles-and-header-values)).

Each position has its rule, built from that position's results: member and variable names, start values (the member
words and five more), and the name of each declaration kind (the member words, the name-only words, addresses and block
numbers, with the exceptions above). For every one of the 567 probed words and all seven positions the code decides as
TIA did; the test `SweepResultsAreMatched` holds it to [`refused.json`](../../fixtures/scl-reserved-words/refused.json).
STL/AWL and `SIMATIC_SD` sources are not checked.

## Routes and earlier changes

Two routes generate blocks or types from SCL text: `source_upsert` (`ApplySourceUpsert`, also for patches and batch
items) and `type_source_upsert` (`ApplyTypeSourceUpsert`). Both are checked at prepare. `tia_create_scratch` generates
its fixed built-in fixture source, which the test `RepositorySourcesPass` checks with the repository's SCL, UDT and DB
fixtures. The V19 worker has no source route.

The scanner was also run over every SCL, UDT and DB source kept in this machine's local change and probe artifacts
(1,887 files; 412 binary, locked or larger than 4 MB were skipped; no file failed to tokenize). It reported one file:
the requested source of a `source_upsert` change on a scratch project on 26 November 2026, a draft of the DB in
[`probe_block_import_readback.py`](../../scripts/probe_block_import_readback.py) with the member `Counter : Int := 3;`.
That apply had failed with TIA's syntax error at the same word and ended `recovery_required`; the committed probe
declares `Count`. It is an earlier instance of the 8 December failure, which the pre-flight now refuses at prepare.
