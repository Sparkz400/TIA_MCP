# Drive IO address bands — 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.address-band.20261209`](../../evidence/local.drives.address-band.20261209.json) | `qualify_drive_address_band.py` | passed |

`drive_io_address_band_plan` and `drive_address_band_move` (#370, part 3) verify the IO address band of a project's
drives and move telegram start addresses into a free range. Two runs on Debug builds of commit `45804401`, each in its own
owned scratch CPU 1511-1 PN V4.1. The CPU's PROFINET interface and three SINAMICS G120C PN drives D1, D2, D3
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`) joined the subnet `DriveNet` and the CPU's new IO system, in that order, so TIA
Portal gave their main telegrams (telegram 1, 4 input and 4 output bytes) the starts 256, 260 and 264. Two central
DI 16x24VDC modules (`OrderNumber:6ES7 521-7BH00-0AB0/V1.0`) DI_A and DI_B were plugged into the CPU's rail.

## Run A: the shipped worker

| Case | Result |
| --- | --- |
| Band after the fixture | 8 ranges: DI_A I0, DI_B I2 (`DeviceItem.Addresses`), the six telegram ranges (`Telegram.Addresses`), every owner resolved to the CPU's software, no overlap |
| Forced overlap: `hardware_address_set` of DI_A onto D2's input start 260 | prepared (its check reads `DeviceItem.Addresses` only), then refused by TIA Portal itself at `Address.StartAddress`: "Diese Adresse wird bereits verwendet. Nächste freie Adresse: 268." The change went `recovery_required`; `change_restore` returned the band unchanged |
| Fragmentation | DI_B moved to I520 (`hardware_address_set`); PLC tag `D1Status` created on `%IW256` (D1's input) |
| Plan for D1..D3, alignment 16, from byte 512 | inputs at 528 (DI_B at 520 skipped; 36 bytes packed at alignment 16), outputs at 512; `changePayload` with six moves |
| No `acceptAddressChange` | `AddressChangeNotAccepted` |
| `D1Status` not acknowledged | `AddressReferenced` naming the tag (`on: old`) |
| `expectedStartAddress` 258 for D1's input | `ExpectedValueMismatch` |
| D3's input onto 520 | `AddressBandConflict` with DI_B |
| D1 and D2 outputs trading places | `AddressBandConflict` (a cycle) |
| `telegram: SafetyTelegram` | `SafetyBoundary` |
| Every refusal | the band read again unchanged |
| Apply of the plan's payload with the tag acknowledged | checkpoint, compile (0 errors; D1..D3 under `notCompiled`), save; readback `drive-address-band-readback` with six `moved` rows, no mismatch and no conflict |
| Independent reads | `drive_observe`: inputs 528/544/560, outputs 512/528/544; the band plan: DI_A and DI_B unchanged, no overlap; `software_inspect`: `D1Status` still `%IW256` (tags are reported, never changed) |
| `change_restore` | restored; band and `drive_observe` equal to the state before |
| D1's output onto D2's output start 260 and D2's output to 1024, listed D1 first | `writeOrder` [1, 0]: D2 written first, then D1; readback without mismatch, `drive_observe` confirmed; restored, band equal to the state before |

A checkpoint restore reopens the checkpoint's copy of the project, so a change applied before an earlier restore cannot be
restored afterwards (`ProjectChanged`); the runner restores each change right after checking it.

## Run B: an `AddressBandQualification=true` worker build

The shipped worker has no injection hook; only this build (copied to `C:\lq\370\qworker`) reads
`TIAMCP_ADDRESS_BAND_FAIL_AT_MOVE`.

| Case | Result |
| --- | --- |
| Three input moves (to 2000, 2016, 2032) with a failure injected before the second write | `AddressMovePartial`, state `recovery_required`; details list D1 `moved`, D2 `failed`, D3 `skipped` with the cause `QualificationFaultInjected`; the band showed D1's input at 2000 and the others unchanged |
| `change_restore` | restored; the band equal to the state before |

## Not covered

No configured overlap was produced natively: TIA Portal V21 refused the overlapping start address on one IO system, so
the overlap listing, `conflictingDrives` and `overlapsResolvedByMove` rest on the offline checks. Only the G120C PN main
telegram and one PLC are exercised; no technology object is connected to a drive (`TechnologyObjectConnected` is covered
offline only). Offline engineering only: no download or commissioning. Drive restart and the safety-parameter copy of
#370 need a real drive online and are not part of this record ([TODO](../TODO.md#drive-io-address-bands-9-december-370)).

## Attempts

Three runner attempts before these two stopped in the runner, not in the kinds, and are not evidence:

1. The first runner applied the forced overlap through the shared helper, which does not restore a failed change; TIA
   Portal refused the write (as above) and the next preparation was refused with the change in `recovery_required`.
2. The second runner restored the ordered move and then the earlier band move; that restore was refused with
   `ProjectChanged` (see run A). Everything before it had passed.
3. Run B's first attempt timed out in `tia_start` (900 s, `TimeoutOutcomeUnknown`) on a machine shared with other owned
   TIA instances; no Portal process of it remained. It was repeated unchanged.

Raw reports (named by their SHA-256): `artifacts/evidence/local.drives.address-band.20261209/` of the main checkout (from
`C:\lq\370\ab_77641459` and `C:\lq\370\aq_be1a3730`).
