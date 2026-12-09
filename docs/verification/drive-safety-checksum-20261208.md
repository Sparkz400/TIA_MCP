# Safety Integrated checksum recalculation — 8 and 9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.safety-checksum.20261208`](../../evidence/local.drives.safety-checksum.20261208.json) | `qualify_drive_safety_checksum.py` | RESULT |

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
FAMILY_ROWS

Third-generation drives list no p9601. Their "SI Freigabe" is p9604 (1 on the G220 and S200, 0 on the S210; the
S220 control unit lists only r9780..r9782 and two module parameters). All of them came from the catalog with
reference checksums (p9729, p9795, p9799, p10099 = 2711724449; p9829, p9895, p9899, p10199 = 2998055602) and
actual checksums of 0 (r9728, r9794, r9798, r9898, r10098, ...), the change-control parameters r9780..r9782 at 0.

The checksum set of the kind (`DriveSafetyChecksumRules.ChecksumNumbers`) is taken from the parameter texts the
drives report (German UI): the actual and reference checksums ("Ist-/Soll-Prüfsumme") of the safety function
configuration (r9728/p9729), the safety enable (r9794/p9795), the PROFIsafe addresses (r9796/p9797), the drive
configuration (r9798/p9799), the device-specific parameters (r10098/p10099), the same for channel B (r9828/p9829,
r9894/p9895, r9896/p9897, r9898/p9899, r10198/p10199), and the change control ("Änderungskontrolle") checksum and
time stamp r9780, r9781, r9782. No recalculation in these runs changed any of them, so the set is pinned by text,
not by an observed change.

## Qualification

RUN_A

RUN_B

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
FAILED_MORE

After `sc_dd2bf918` the kind reads `SafetyCommissioning` only where `FunctionInUse` marks a third-generation drive
object: the G120C PN and the S120 Integrated now refuse as not third-generation, and the G120C's service is never
touched. Whether reading it ends TIA is not established (see [TODO](../TODO.md)).

## Not covered

- A drive with configured Safety Integrated functions. The catalog drives have none, and the public API offers no
  route to configure them (see run B). So no checksum changed in any run: the call's effect on a configured drive,
  and whether the checksum set is complete, remain unobserved.
- Whether one call also recalculates other drives of the project ("all 3rd Gen Drives"): no drive changed in the
  scratch, so the runs cannot tell.
- Online drives, download, RAM-to-ROM, the safety acceptance test and anything that moves an axis.
