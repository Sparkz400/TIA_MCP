# Safety Integrated checksum recalculation — 8 and 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.safety-checksum.20261208`](../../evidence/local.drives.safety-checksum.20261208.json) | `qualify_drive_safety_checksum.py` | passed |

Issue #353 adds the change kind `drive_safety_checksum_recalculate`
([drives guide](../guides/drives.md#recalculate-safety-integrated-checksums-drive_safety_checksum_recalculate)).
It recalculates checksums only. Nothing in this record is a safety acceptance test, a commissioning or a
validation of a safety function; it is engineering evidence that the call is made as described and changes
nothing else.

## Pinned API

From the installed `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Startdrive.xml`
(SHA-256 `a7a1f72b0c7c6aebba4187d21db9931690c6609c154e1b4aa358097ad8f4fa73`) and `Siemens.Engineering.Startdrive.dll`
21.0.0.0 (SHA-256 `3f7536e3135829f79003b701ddbda41db72ba5050857ba145d6402be7c1ff7d7`), the same files the
[activation record](drive-activation-20261208.md) pins:

| Member | Type / signature | XML summary |
| --- | --- | --- |
| `DFI.DriveFunctionInterface.SafetyCommissioning` | property, `SafetyCommissioning` | "Execute CRC Calculation for 3rd Gen Drives" |
| `DFI.SafetyCommissioning` | class | "This class is responsible to execute CRC Calculation for 3rd Gen Drives" |
| `SafetyCommissioning.UpdateCheckSums` | `bool UpdateCheckSums()` | "Perform CRC Calculation for all 3rd Gen Drives" |
| `DFI.DriveFunctionInterface.FunctionInUse` | property, `FunctionInUse` | "Gets the FunctionInUse object" (its class: "configure FIU for 3rd Gen Drives") |

The kind reads `FunctionInUse` only to decide whether a drive object is third-generation, and never calls a
member of it. Nothing else of `SafetyCommissioning` is used. This is a public route, so no Openness gap is
recorded; [G-014](../reference/openness-gaps.md#g-014-calculate-motor-and-controller-data-of-a-drive-offline)
(motor and controller data) is a different calculation and stays open.

## Families

Six drives were added to an owned scratch CPU 1511-1 PN through `hardware_add` from the catalog entries the
activation record used, and the project was compiled:

| Family (catalog entry) | `FunctionInUse` | `SafetyCommissioning` | `UpdateCheckSums()` | Safety parameters listed (p/r 9300..10999) |
| --- | --- | --- | --- | --- |
| G220 (`6SL41xx-2xxxx-xxBx/V6.6/G220`) | yes | yes | `true` | 915 |
| S210 (`6SL5310-1BE17-0xFx/V6.4/S210`) | yes | yes | `true` | 649 |
| S200 (`6SL5510-1BE17-0AFx/V6.5/S200`) | yes | yes | `true` | 392 |
| S220 control unit (`6SL5140-3MA00-0Axx/V6.6/S220`) | yes | yes | `true` | 12 |
| S120 Integrated (`6ES7615-xDS1x-0xxx/V5.2.3/S120`) | no | not exposed | refused (`UnsupportedCapability`) | 1314 |
| G120C PN (`6SL3210-1KE32-4UF1/4.7.14`) | no | not read (answered with an object in the first builds) | refused (`UnsupportedCapability`) | 887 |

Third-generation drives list no p9601. Their "SI Freigabe" is p9604 (1 on the G220 and S200, 0 on the S210; the
S220 control unit lists only r9780..r9782, p9670, p9699 and r9994). All of them came from the catalog with
reference checksums (p9729, p9795, p9799, p10099 = 2711724449; p9829, p9895, p9899, p10199 = 2998055602) and
actual checksums of 0 (r9728, r9794, r9798, r9898, r10098, ...), the change-control parameters r9780..r9782 at 0.

The checksum set of the kind (`DriveSafetyChecksumRules.ChecksumNumbers`) is taken from the parameter texts the
drives report (German UI): the actual and reference checksums ("Ist-/Soll-Prüfsumme") of the safety function
configuration (r9728/p9729), the safety enable (r9794/p9795), the PROFIsafe addresses (r9796/p9797), the drive
configuration (r9798/p9799), the device-specific parameters (r10098/p10099), the same for channel B (r9828/p9829,
r9894/p9895, r9896/p9897, r9898/p9899, r10198/p10199), and the change control ("Änderungskontrolle") checksum and
time stamp r9780, r9781, r9782. Run B observed four of them change (below); the others are pinned by text only.

## Qualification

Debug builds of the source of commit `e4cc3cec` (the C# is unchanged up to the evidence commit), the Host started with
`--enable-safety-changes` after a first Host without it refused the kind with `SafetyChangesDisabled` before the worker.
Because the owned TIA was ended from outside again and again (see below), run A was split over three shorter runs, each
on its own owned scratch CPU 1511-1 PN with the drives it needs; all three read p/r 9300..10999 of every drive before and
after each apply and at the end, using the listed numbers of the full read in `sc_dd2bf918`:

| Report | Drives | Cases | Result |
| --- | --- | --- | --- |
| `sc_119b1898` | G220, G120C PN, S120 Integrated | G120C and S120 refused as not third-generation; an empty selection without `emptyAcknowledged` refused; the same drive object twice, an unknown drive object, an unknown hardware path, an unknown field refused; `compile=true` refused at apply (change stays `prepared`); G220 recalculated; an acknowledged empty selection applied with checkpoint and no native call (both rows `ineligible`); a preview prepared before a competing `drive_function_in_use_set` refused with `StaleRevision` | passed |
| `sc_cb3a4dff` | S210, S200, S120 Integrated | the refusals above for this set; S210 and S200 recalculated one by one; a batch S210, S200, S120 (two `recalculated`, one `ineligible`); acknowledged empty selection | passed |
| `sc_e18c74c3` | S220 control unit | the refusals for one drive; S220 recalculated | passed |

Every recalculation: checkpoint save and archive first, `UpdateCheckSums()` returned `true` (`outcome: recalculated`),
the change's own comparison found 0 changed parameters of 6098 (G220), 3221 (S210), 3048 (S200) and 1873 (S220), stage
`safety_checksum_parameters_verified`, project saved, and the runner's independent read of every drive in the scratch
showed no change. All three and run B ran on worker SHA-256 `4c741e97...` (run B: the qualification build `6eeb895d...`), recorded in
each report.

Run B, `sq_834d2166`, used a worker built with `-p:DriveSafetyChecksumQualification=true` (not shipped) on an owned
scratch with an S210 and an S200:

- **Interruption.** A fault injected on the S200 after the checkpoint and before the first native call left the change
  `recovery_required` (`QualificationFaultInjected`, stages `prechange_project_saved`, `recovery_archive_created`); `change_restore`
  restored it, and no safety parameter of either drive differed afterwards.
- **Can the public API enable Safety Integrated offline?** The fixture wrote p9604 ("SI Freigabe") on the S210 from 0 to 1
  through the public `DriveParameter.Value` setter: Startdrive accepted it, and no other listed safety parameter changed
  (the reference checksums stayed 2711724449 / 2998055602, the actual ones 0). This enables the safety function set only;
  it configures no safety function, so the drive is not a commissioned safety drive. The shipped kinds never write
  p9604: the drive parameter kinds refuse p9300..p10999 as protected (`DriveWriteRules`).
- **Recalculation on that drive.** `UpdateCheckSums()` returned `true` and changed exactly four parameters, all in the
  checksum set: p9729 and p9799 from 2711724449 to 3482083230, p9829 and p9899 from 2998055602 to 3440585987 (reference
  checksums of the safety function configuration and the drive configuration, channels A and B). The actual checksums
  (r9728, r9798, r9828, r9898) stayed 0 offline, the change-control parameters r9780..r9782 did not change, and nothing
  else of the 3221 parameters changed.

## Failed attempts

All on Debug builds of the working tree, all with the owned TIA ending from outside the run. A watcher logged the
`Siemens.Automation.Portal` processes from run 3 on: in each loss, TIA instances of other sessions on the machine
ended in the same minutes, and once all running instances ended in the same second.

| Report | Where TIA was lost |
| --- | --- |
| `sc_b12204d1` | during the G120C PN preview, which read `SafetyCommissioning` (the build then read it on every drive object) |
| `sc_c272f1fb` | during the first parameter capture, before any `SafetyCommissioning` read |
| `sc_dd2bf918` | 8 s after the G120C PN preview returned (`SafetyCommissioning` answered with an object, eligible); the next refusal saw a disposed project |
| `sc_dd268d99` | during the mixed batch, after all four families had applied (`true`, nothing changed); the S120 row is not read |
| `sq_fa58bb40` | run B, during the first parameter capture |
| `sc_d1ddc40f`, `sc_b193a239`, `sc_5de02978` | split runs: during scratch creation, the first parameter capture and the project compile |
| `sc_4b1e0dd0` | the unsplit run again, during the batch after all four families had applied |
| `sq_cb757040` | completed, but the fault was armed on the fixture drive too, so the configured recalculation was never called (runner fixed) |
| `sq_1dc1ec71`, two more `sq_` reports | during the configured S210 apply (4 s after the checkpoint, another session's TIA ended in the same 2 s) and twice during scratch creation |
| `sc_f24a6866` | during the S210/S200/S120 batch apply, before its checkpoint (the change stayed `prepared`) |
| `sc_985ef457`, `sc_a44e6139`, `sc_7f556bdb` | during hardware creation and scratch creation |
| `sc_9cc7280c`, `sc_67943204`, `sc_2340d792` | passed, but on an earlier build of the same source (worker `37dbeb03...`, since overwritten); rerun on the build the evidence names |

After `sc_dd2bf918` the kind reads `SafetyCommissioning` only where `FunctionInUse` marks a third-generation drive
object: the G120C PN and the S120 Integrated now refuse as not third-generation, and the G120C's service is never
touched. Whether reading it ends TIA is not established (see [TODO](../TODO.md)).

## Not covered

- A drive with configured safety functions (monitoring functions, F-DI, PROFIsafe): only the safety enable p9604 was
  set, on one S210. The checksum parameters outside the four observed ones are pinned by their texts only.
- Whether one call also recalculates other drives of the project ("all 3rd Gen Drives"): in run B the S200 of the same
  scratch did not change when the S210 was recalculated, but its own recalculations never changed it either (its p9604
  is 1 from the catalog), so the runs cannot tell.
- Online drives, download, RAM-to-ROM, the safety acceptance test and anything that moves an axis.
