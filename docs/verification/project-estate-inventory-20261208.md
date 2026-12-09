# Project estate inventory (`project_estate_inventory`) — 8/9 December 2026

| Evidence | Runner | Result |
| --- | --- | --- |
| [`local.project.estate-inventory.20261208`](../../evidence/local.project.estate-inventory.20261208.json) | `qualify_project_estate_inventory.py` | passed (attempt 6) |

Issue #366 adds `project_estate_inventory`: one device, drive and network identity inventory across
many unopened project files in one bounded run, with a retained report
([drives guide](../guides/drives.md#survey-drives-across-many-projects-project_estate_inventory)).

## Fixture

Owned scratch projects created by the runner on TIA Portal V21 (CPU 1511-1 PN in each):

| Input | Content |
| --- | --- |
| A | The CPU (192.0.2.10) and a SINAMICS G120C PN (`OrderNumber:6SL3210-1KE32-4UF1/4.7.14`, 192.0.2.21) on its PROFINET IO system |
| B | The CPU, a G220 (`OrderNumber:6SL41xx-2xxxx-xxBx/V6.6/G220`) and an S210 (`OrderNumber:6SL5310-1BE17-0xFx/V6.4/S210`), not networked, compiled |
| Z | The `.zap21` archive of B (`project_archive`) |
| C | The CPU only |
| Failing files | a corrupt `.ap21`, an `.ap20`, an `.als21` (allowlisted on purpose), a missing path and a `.txt` the allowlist ignores |

## Result

In an empty owned Portal, one call with five explicit paths and a folder (allowlist `.ap21`, `.ap20`,
`.als21`, recursive) resolved eight projects, ignored the `.txt` and finished in 19.5 s:

- With the default `openMode` (`originalReadOnly`), A, B and C were opened as secondary, read-only
  projects, read and closed; the archive was retrieved into an owned folder that was deleted.
  Nothing was saved, compiled or upgraded, no project was left open, and the run was `complete`.
- The four failing files became rows and the run continued: `InputNotFound`, `InputOpenFailed`
  (with TIA's native message), `UpgradeRequired` (file version 20) and `UnsupportedInput`. The
  aggregate named each one.
- Rows: 9 devices, 5 drives, 11 interfaces; every firmware value was native (no inferred row). The
  G120C drive row carries 6SL3210-1KE32-4UF1, 4.7.14, IP 192.0.2.21 and its PROFINET device name;
  the G220 and S210 rows carry their head module's order number and firmware (V6.6, V6.4) with
  `identityFrom: headModule`, their drive object numbers, and their motors as `componentItems`.
- The archive of B inventoried exactly as B.
- `report.json` (35,452 bytes) and `report.csv` (14,358 bytes) matched the sha256 and size returned;
  every row section was paged seven rows at a time.
- The content hashes of every source folder and of the archive were unchanged.
- A second call with `openMode: "workingCopy"` read A, B, C and the archive from owned copies (opened
  primary), deleted every copy, gave rows equal to the read-only open and left the sources unchanged.
- The device and drive rows of A, B and C equalled `device_inventory` and `drive_observe` on the same
  project opened directly with `project_open` (`readOnly`), including the drive object numbers and
  the components `drive_observe` lists under `driveObjectsListedAt`.

## Findings

- **Read-only open is enough.** A project opened with `ProjectOpenMode.Secondary`, with no other
  project open, reads devices, Startdrive drives and network interfaces in full; the rows equal
  those from an owned working copy opened primary, and the content hashes of every source folder
  and of the archive are unchanged. Attempt 2 compared both modes, attempt 6 made the
  read-only open the default and kept the working copy as `openMode: "workingCopy"`.
- **G220 and S210 drive identity.** Startdrive lists the drive objects at a drive control item
  (`System:Rack.G220`, `System:Rack.S210-3`) whose own and parent attributes carry no order number
  or firmware; the order number and firmware sit on the device's head module, which is not an
  ancestor. The drive row takes them from there (`identityFrom: headModule`, with the source path).
  The motor item is a second `DriveObjectContainer` host whose objects are listed at the drive
  control item (`driveObjectsListedAt`); it is reported under `componentItems`, not as a drive.
  Attempt 1 failed on this (a drive row without an order number).
- **G120C attributes not listed.** The G120C PN head item answers `GetAttribute("OrderNumber")` and
  `GetAttribute("FirmwareVersion")` (6SL3210-1KE32-4UF1, 4.7.14) but does not list them in
  `GetAttributeInfos`, so `device_inventory` reports both `notExposed`. The estate reads them by
  name (equal to `drive_observe`'s identity of the same item); see [TODO](../TODO.md).
- **Commissioning interface by classification.** The G220 and S210 Ethernet commissioning interface
  (`InterfaceType` Ethernet, `InterfaceOperatingMode` None, no IO connector or controller) is
  classified `ethernetNoIo` and excluded from the drive's network identity; the S210's and G120C's
  PROFINET interfaces (`IoDevice`) and the CPU's (`IoController`) are `profinetIo`.

## Attempts

| Attempt | Report | Outcome |
| --- | --- | --- |
| 1 | `C:\lq\366\pe_c3064109` | Failed: G220/S210 drive rows had no order number (identity only on the head module) and their motors were listed as drives; the G120C device row showed only inferred firmware. Fixed in the reader and rows. |
| 2 | `C:\lq\366\pe_2eec3e19` | Passed on an uncommitted build with the working copy as default; the read-only open gave equal rows and unchanged hashes, so it became the default. |
| 3 | `C:\lq\366\pe_d510022d` | The owned TIA was killed by an external process while the runner created project C ("TIA Portal has either been disposed or stopped running"); every Portal process on the machine was gone. |
| 4 | `C:\lq\366\pe_c35eda26` | Lost the owned TIA to an external process kill while creating project A. |
| 5 | `C:\lq\366\pe_2d0f82ba` | Lost the owned TIA to an external process kill while creating project A ("TIA Portal cannot be accessed because it has either been killed or is no longer running"). |
| 6 | `C:\lq\366\pe_2960def4` | Passed on commit `1280996e`. |

## Not covered natively

- UMAC-protected, multiuser and other-Portal-locked projects (expected `UmacCredentialRequired`,
  `UnsupportedInput`, `ProjectLocked`); a machine without Startdrive (`DrivesUnavailable`).
- S120 and S220 drives, PROFIBUS interfaces, large projects.
- The time budget, project timeout, a lost worker and item truncation (offline tests only).
