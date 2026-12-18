# Drive motor projection — 8 November 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.drives.motor-configure.20261108`](../../evidence/local.drives.motor-configure.20261108.json) | `qualify_drive_motor.py` | passed |

Startdrive's `HardwareProjection` holds the motor of a drive data set: `GetCurrentMotorConfiguration` returns its
nameplate entries, `ProjectMotorConfiguration` writes them, and `SetMotorType` chooses a motor without a Siemens code
number. A read-only probe found that a SINAMICS G120C PN answers every motor and encoder read with
`EngineeringTargetInvocationException`, while a G220 (V6.7) reads motor data sets 0 and 1: 13 required entries (p133,
p304–p311, p322, p335, p601) and 6 optional ones. The G120C finding was incomplete: its drive had no motor type yet
([re-run of 18 December](#re-run-of-18-december-2026)).

The new change kind `drive_motor_configure` takes the drive, its drive object handle, `driveDataSet`, an optional
`motorType` and entries with their expected current values. On an owned scratch CPU 1511-1 PN V4.1 with a G220:

| Case | Result |
| --- | --- |
| p304 400 V, p305 2.6 A, p307 1.1 kW, p310 50 Hz, p311 1440 rpm, p308 0.82 on data set 0 | applied (checkpoint, device compile, save), read back through the change and `drive_observe` |
| `change_restore` of that change | the original entries (230 V, 0, 0, 50, 0, 0) again |
| Stale expected value, unknown entry, a number for a text entry, a code-number motor type, the other handle | `ExpectedValueMismatch`, `ParameterNotFound`, `InvalidRequest`, `UnsupportedCapability`, `DriveObjectHandleMismatch`; nothing changed |
| `motorType: InductionMotor` | refused by Startdrive at apply: "use PlugNew to create the motor first" (the G220's motor is a plugged hardware item); restored from the checkpoint, data set unchanged |

Not covered: the motor type on a drive that accepts it, other data sets, encoder projection, motor identification,
online access and download.

## Encoder projection

On the same day a candidate kind `drive_encoder_configure` ran on a fresh G220 (`local.drives.encoder-boundary.20261108`). Encoder 0 read no
configuration (`EngineeringTargetInvocationException`, as for encoders 1..3 in a probe). The kind's typed refusals held
and changed nothing. Startdrive then refused `HardwareProjection.SetEncoder` for four encoders (HTL/HTL, Terminal/HTLTTL,
DSub/HTLTTL, SSI/SSIProtocoll) with "Please use PlugNew to create the motor first", the answer `SetMotorType` gives; each
failed apply was restored from its checkpoint and encoder 0 stayed without a configuration. On the G220 the motor and
encoder are plugged hardware items, so encoder projection is a V21 boundary there, and the candidate kind was removed
instead of shipped unverified. The runner and kind are in the evidence's source commit.

## Re-run of 18 December 2026

The G120C finding above was incomplete: its drive had no motor type. On Siemens' question whether a motor type was
configured, [`G120cMotorProbe`](../../scripts/native/G120cMotorProbe/Program.cs) repeated the calls directly through
Openness. It started its own TIA V21 without UI and created an owned scratch project with one SINAMICS G120C PN
(`OrderNumber:6SL3210-1KE21-3AF1/4.7.14`). It printed the full exception messages, which the November probe had not
recorded:

| Step | Motor data set 0 | Data set 1 | Encoder 0 |
| --- | --- | --- | --- |
| Freshly added drive | "No motor type is defined. Please set an appropriate motor type first." | "Invalid Dataset number! Please use an existing Dataset." | "The selected device does not support the encoder projection." |
| `SetMotorType(MotorType.InductionMotor, 0)` returned | p304=400, p305=0, p307=0, p310=50, p311=0, p335=0; no optional entries | as above | as above |
| `ProjectMotorConfiguration` with p305=2.6, p307=1.1, p311=1440 | read back: p304=400, p305=2.6, p307=1.1, p310=50, p311=1440, p335=0 | as above | as above |

All three failures were `EngineeringTargetInvocationException`. On a G120C PN the motor projection works once a
motor type is set; the drive has only data set 0 and declines encoder projection by an explicit message. Openness gap
G-007 was withdrawn on this basis. `drive_motor_configure` itself was not run on the G120C. `drive_observe` now
reports Startdrive's message next to the exception type of a refused data set or encoder number.
