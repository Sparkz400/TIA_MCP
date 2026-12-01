# Configured network inspection

`hardware_inspect` retains its bounded hardware/address/channel inspection and adds native offline network associations. Its `hardwarePath` is a device-item path (same-named sibling items share one and are both returned) or a device path for all items of that device (`selection.kind` says which):

- `network.nodes`: native node name/type, exposed attributes and connected subnet reference. Global subnet paths require native equality with the observed project collection. Internal or unobserved subnets remain unresolved.
- `network.ioControllers`: native I/O system name/number/subnet, resolved controller owner hardware path and assigned connector owners.
- `network.ioConnectors`: native connected I/O-system reference and exposed connector attributes. `notAssigned` and `notConnected` are distinct from unavailable getters.
- `network.ports`: each port of the interface (`portIndex`, the port's own hardware path) with the hardware paths of its configured partner ports (`NetworkPort.ConnectedPorts`).
- `network.transferAreas`: on an interface in I-device mode only (`InterfaceOperatingMode` includes `IoDevice`), each transfer area by name with its type, direction, position number, both lengths and its local and partner addresses (`NetworkInterface.TransferAreas`).
- `network.mrp`: on an interface exposing `MrpInstancesOwner`, each MRP instance with its name, connected MRP domain, `MediaRedundancyRole` and the owners of `RingPort1`/`RingPort2`.
- `gsd` / `gsdDevice`: `GsdId`, `GsdName`, `GsdType` and the PROFINET/PROFIBUS flags of a GSD device item, and of its GSD device on root items. `gsdExportAvailable` tells whether the item exposes the I-device `GsdExportProvider`.

Owner paths come from native engineering-object equality and bounded native ancestry. Names and address overlaps are never ownership proof. Individual getter failures retain earlier metadata and appear in warnings. `network.scopeComplete` becomes false on truncation, failed getters or unresolved association owners. Hardware lookup is capped at 50,000 items; global subnet resolution examines at most 5,000 subnets. The public `maxItems` budget still applies to emitted rows, attributes and associations.

The output is an offline configured view. It does not establish physical cables, live connectivity or electrical channel mappings. Inspection itself does not create distributed I/O. Explicit prepared engineering changes remain separate from inspection.

Native API basis: Siemens V21 [I/O systems of an interface](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-on-networks/get-master-system-or-io-system-of-an-interface) and the installed `Siemens.Engineering.Base.xml` members for `NetworkInterface.IoControllers`, `IoConnectors`, `IoSystem.ConnectedIoDevices` and `IoConnector.ConnectedToIoSystem`. The implementation preserves the native associations; empty fixture enumeration does not qualify populated distributed-I/O topology.

`scripts/qualify_project_reviews.py --check-network` uses a fresh owned scratch CPU, creates an explicit subnet through the existing prepared workflow and checks its exact readback.

The 9 October native run (`artifacts/continuation-20261009/reviews-network-native-03.json`) passed the explicit `ReviewSubnet` readback with complete selected-interface coverage on build `b2a680e2694d441384ccb963fe5298d0`. The native controller correctly reported no assigned I/O system and no connectors. Review capture, comparison, comment search, offline restart and exact owned process exit also passed.

The later populated network run (`artifacts/continuation-20261009/network-populated-native-01.json`) passed on build `0fa1d22835e9487d88b8c48a32da154c`. An independent native seeder created a CPU 1511-1 PN V4.1 and an IM 155-6 PN ST V6.4 from exact installed catalog entries. It assigned connector 0 to `ProofIoSystem` on `ProofSubnet`, verified native object equality and persisted the association through save/reopen. The device exposes four connectors; the MCP correctly retained one assigned and three unassigned connectors, the exact controller owner, reverse assigned-device reference and global subnet identity. Both fresh MCP worker sessions passed and all three owned TIA process exits were observed through captured handles. Independent native fixture (`artifacts/n14/native.json`).

This is configured-association inspection evidence for those exact devices. The fixture does not qualify complete remote-I/O module engineering, compilation, multi-controller/shared-device assignments, runtime or physical wiring. The first seeder attempt incorrectly assumed exactly one connector and remains recorded as a failed fixture attempt in `artifacts/n13/native.json`.

## Reviewed remote-I/O engineering

The 12 October implementation adds three prepared change kinds alongside the existing catalog-driven `hardware_add`, `hardware_plug`, `hardware_address_set` and `network_configure` routes:

| Kind | Payload and boundary |
|---|---|
| `hardware_move` | `hardwarePath`, `positionNumber`. Moves an eligible pluggable module within its existing native rack, after `CanPlugMove` succeeds. Built-in and software-bearing items are excluded. Cross-rack movement is not implemented. |
| `hardware_channel_attributes` | `hardwarePath`, `channelType`, `channelIoType`, `channelNumber`, `attributes`. All four selectors must identify one native channel. Every field must be in the reviewed allowlist and expose native read/write access. |
| `network_io_assign` | `hardwarePath`, `connectorIndex`, `controllerHardwarePath`, `controllerIndex`, and `createIoSystemName` only when the selected controller has no system. Both interfaces must already expose one node on the same native subnet. To disconnect, supply `hardwarePath`, `connectorIndex`, `disconnect: true`, without controller/create selectors. `sharedDevice: true` adds or removes a further controller on another connector of the same interface ([shared devices](#shared-devices)). |

`hardware_inspect` reports native `controllerIndex` and `connectorIndex` values. These indexes identify the observed collection, not a guessed controller by name. Preparation binds them to the project fingerprint. Channel inspection reports the bridge allowlist separately from native access and exposes native enum values when available; a symbolic enum's existence does not establish that every member is accepted by every module.

Controller assignments require the selected PLC's native ownership. Without `sharedDevice`, a second assigned connector anywhere on the remote station, shared/foreign address ownership, unresolved ownership and same-system no-ops are rejected. The bridge verifies the selected forward association, the new system's reverse association and removal from the previous system's reverse association. Shared devices follow their own rule ([below](#shared-devices)).

All five module/slot/channel/address/controller operations require compilation and a whole-project checkpoint. Their preservation manifest captures all observed hardware paths/type identifiers/slots, reviewed hardware and channel fields, configured address ranges/owners, node settings and exact I/O-system assignments. An operation-specific comparison permits only the reviewed change and its explicitly bounded dependent effects. Unrelated changes fail with `MutationVerificationFailed` and retain the archive. Archive retrieval must match the exact prechange configured manifest before recovery reports success. Unknown vendor payloads and parameters outside the reviewed allowlist are outside this metadata contract.

`scripts/qualify_remote_io.py` creates its own scratch CPU and selects an IM 155-6 PN ST and DI module from the installed catalog. It exercises prepared assignment/module/slot/address/channel changes, compilation, a fresh owned TIA/worker reopen, disconnect and archive recovery. It records each gate separately and never treats API availability or a passing pure test as native qualification. The three new feature-catalog entries remain unverified until corresponding native evidence is recorded. The focused `TiaMcp.HardwareEngineering.Tests` suite covers permitted changes and rejection of collateral module, channel, address, controller and second-interface changes.

The first 12 October native attempt (`artifacts/p16n/native-01.json`) found that a newly created IM 155-6 PN ST V6.4 cannot compile before its submodules are assigned. It stopped at the existing `hardware_add` prerequisite with five native unassigned-submodule errors; none of the new operation gates ran. The checkpoint was retrieved successfully and the exact owned TIA process, worker and host exited cleanly. The runner now uses the existing explicit `compile=false, save=false` option only for head/subnet prerequisites and requires full compilation at the first controller assignment. The failed attempt remains preserved.

The second native attempt (`artifacts/p16n/native-02.json`), on isolated worker `b3`, reached a zero-error controller-assignment compile. TIA automatically added a server module and its diagnostic child. The strict preservation comparison rejected that undeclared addition, retained the failure and restored the exact prechange hardware manifest; the restore reported `configured_hardware_recovery_verified`. All owned TIA/worker/host handles exited. This is evidence of the rejection and recovery boundary, not a passing controller-engineering qualification.

`network_io_assign` now accepts an optional explicit `expectedServerModule` contract for that captured initial IM `OrderNumber:6ES7 155-6AU02-0BN0/V6.4` profile. Its required fields are `name`, exact `typeIdentifier: "OrderNumber:6ES7 193-6PA00-0AA0/V1.2"`, `containerHardwarePath`, `positionNumber: 1`, and exactly six string `attributes`: `AdditionalInformation`, `Author`, `Comment`, `LocationIdentifier`, `Name`, `PlantDesignation`. Preparation proves that the native container is the head's own rack, slot 1 is empty and neither the expected subtree nor another server of that type exists. The preview lists the expected server and its exact captured diagnostic child, including the unowned zero-length diagnosis address at -1. The expectation comes entirely from the reviewed request and fixed captured child metadata. Missing, extra or changed generated metadata still fails preservation. Omitting this contract preserves the earlier strict behavior; it is not a general exemption for generated hardware or automatic slot shifts.

The third attempt (`artifacts/p16n/native-03.json`), on isolated worker `b5`, stopped at `tia_start` with a native `EngineeringSecurityException` security timeout. No project or mutation request was dispatched. Its host and worker exited cleanly; separate reconciliation (`artifacts/p16n/native-03-startup-reconciliation.json`) retains the later observed Portal absence without claiming a captured-handle exit. A single empty startup diagnostic (`artifacts/p16n/startup-b5-01.json`) using the identical binaries then started successfully, but its host/worker shutdown and exact Portal-handle wait did not complete within their bounds after successful detach. Further startup attempts were stopped. These are per-launch startup/cleanup observations, not license conclusions or positive module/slot/channel/address/controller qualification. The explicit companion implementation remains supported by 39 offline preservation checks, including the fixed native-02 manifest, while a fresh positive engineering run remains required.

A later read-only observation (`artifacts/p16n/startup-b5-01-late-reconciliation.json`) found both diagnostic process IDs absent. The original cleanup failure remains unchanged, and later absence is not presented as an exit observed through the original captured handle.

The separately admitted fourth attempt (`artifacts/p16n/native-04.json`) started successfully and again reached a zero-error assignment compile, then rejected preservation and restored its checkpoint. Its exact owned Portal, worker and host exited cleanly. The serialized delta audit (`artifacts/p16n/native-04-delta-audit.json`) verifies that the only changes were the two requested controller/connector associations and the two independently previewed companion rows; all other serialized fields and the recovered manifest match exactly. This does not change the failed native result.

The focused in-memory regression reproduced a Newtonsoft distinction hidden by serialization: converting a nullable native string directly produces a `String` token with a null value, while the explicit companion contract contains a `Null` token. Capture now creates canonical JSON null for nullable `typeIdentifier` and `containerPath` fields. The preservation comparator remains unchanged and continues to reject omitted fields, empty strings and wrong types. The isolated b6 receipt (`artifacts/p16n/implementation-manifest-03.json`) records a clean worker build and 46 passing hardware checks, including the original mismatch. Native positive module/slot/channel/address/controller qualification remains required on the corrected build.

On 13 October, the separately admitted fifth attempt (`artifacts/p16n/native-05.json`)
used the unchanged combined b7 worker and passed controller assignment, full two-target
compilation, configured preservation and save. The independent assignment audit (`artifacts/p17n/native05-assignment-audit.json`)
checks all 15 existing rows and the two exact pre-reviewed generated companion rows,
the two requested associations, complete zero-error compiler diagnostics and exact
owned Portal/worker/host exits. This establishes the scoped assignment result only.

The full attempt remains failed: its next fixture step tried to plug a DI module
into slot 1, already occupied by the generated server. All three installed DI
candidates returned `IncompatibleHardware` during preparation; no module mutation
was dispatched. Module/channel/address gates, fresh reopen and recovery were not
reached. The old failures remain unchanged.

The corrected qualification fixture explicitly moves that exact server from slot 1
to vacant slot 4 using `hardware_move`, with its own checkpoint, full compile and
strict preservation. It then requests DI creation at slot 1 and DI movement to slot 3.
Seven offline fixture checks reject changed companions, duplicate identities,
missing racks and occupied destination slots. The native06 readiness receipt (`artifacts/p17n/native06-readiness.json`)
records the expected single-field server delta and unchanged b7 binary. No generic
native slot-shift exemption was added.

The sixth attempt (`artifacts/p17n/native-06.json`) passed controller assignment,
explicit server relocation, DI creation, DI slot movement and input address change,
each with full two-device compile, strict configured preservation and save. The
independent audit (`artifacts/p17n/native06-engineering-audit.json`) binds all ten
before/after manifests, checks each exact delta and complete diagnostic tree, and
verifies owned Portal/worker/host exits. The full attempt remains failed: every DI
channel exposes the reviewed `InputDelay` as native read-only. The writable native
`ParameterSettings` field is outside the reviewed bridge route. No channel mutation,
reopen or recovery was dispatched, and this result does not qualify those gates.

The qualifier defaults to the full route and retains that failure. An explicit
`--scope configured-module-lifecycle` candidate can test the remaining configured
module persistence and recovery gates while retaining complete unsupported-channel
observations. Missing or erroneous channel metadata cannot establish that scope.
Its completion requires fresh-process readback, exact compiled-manifest comparison,
checkpoint recovery, disconnect outcome/recovery and recovered fresh-process reopen.
Both successful and expected-negative disconnect compilation require complete
independent diagnostics; a negative result must contain actual native errors.
Even a completed limited run leaves `fullRemoteIoRouteQualified` and
`channelWriteQualified` false.

The separately admitted seventh attempt (`artifacts/p17n/native-07.json`)
passed all nine gates of that limited scope on the unchanged b7/fa0067 binaries.
Its independent audit (`artifacts/p17n/native07-independent-audit.json`)
verifies the initial engineering deltas, complete two-device diagnostics, exact
fresh-process manifests, address checkpoint recovery, and restored fresh reopen.
Disconnect produced an actual native compile error with complete diagnostics; its
exact checkpoint recovery then restored the compiled configuration. All three
owned Portal/worker/host lifetimes exited cleanly. The eight DI channels still
expose `InputDelay` as native read-only, and no channel or `ParameterSettings`
mutation occurred. The full sixth attempt remains failed and unchanged; the
seventh result qualifies only the explicit configured-module lifecycle profile.

## 24 October requalification on current main

Two scenarios ran once each on the current bridge (owned scratch projects, English TIA UI).
Both records are retired from the catalog; the current evidence is the 28 October re-runs
`local.remote-io.lifecycle.rerun.20261028` and `local.remote-io.full-route.rerun.20261028`.

| Evidence | Profile | Result |
| --- | --- | --- |
| [`local.remote-io.lifecycle.20261024`](../../evidence/local.remote-io.lifecycle.20261024.json) | `--scope configured-module-lifecycle --module di`, IM 155-6 PN ST V6.4 + DI 8x24VDC ST | All nine lifecycle gates passed. The DI's `InputDelay` stays native read-only; no channel write. |
| [`local.remote-io.full-route.20261024`](../../evidence/local.remote-io.full-route.20261024.json) | `--scope full --module ai`, IM 155-6 PN ST V6.4 + AI 4xU/I 2-wire ST V2.0 | All ten gates passed, including `Smoothing` None→Weak on analog input channel 0; `channelWriteQualified` and `fullRemoteIoRouteQualified` are true. |

Each step uses a full two-device compile, complete diagnostics and strict configured
preservation. The disconnect produced an actual native `CompileFailed`, and its
checkpoint was restored in the same worker session. This is also the first native
exercise of the shared admission rule that a structured worker failure is a returned
outcome.

Two findings preceded these runs:

- **Generated server-module name.** TIA names the generated server module in its UI
  language (`Server module_1` in English, `Servermodul_1` in German). The qualifier now
  declares the localized name, chosen from the observed interface name, before the
  assignment. The bridge contract was already name-agnostic.
- **Writable channel settings on the AI module.** The ET 200SP AI channels expose
  `Smoothing`, `OperatingType`, `OperatingRange` and `InterferenceFrequencySuppression`
  as native ReadWrite. The original guessed names `MeasuringType` and `MeasuringRange`
  do not exist on this module. Only `Smoothing` was added to the reviewed channel
  allowlist: it is a documented V21 enum (`Siemens.Engineering.HW.Smoothing`) with no
  address or wiring effect. The qualifier restricts it to the ET 200SP levels
  None/Weak/Medium/Strong rather than every member of the shared enum.

**Qualified topology.** This is one CPU 1511-1 PN controller assigning connector 0 of
one ET 200SP IM 155-6 PN ST V6.4 with one DI or AI module, plus the explicit
generated-server companion. The following stay outside the advertised route, each
needing its own scope and evidence:

- other module families and other companion layouts;
- shared devices and multi-controller assignments (since then `sharedDevice` and `hardware_shared_device_access`, [below](#shared-devices));
- cross-rack moves;
- channel settings other than `Smoothing`.

## Port topology, module replacement and GSD export

Five prepared kinds and one read-only tool extend the hardware routes (ledger X10). Their
native qualification is recorded per feature in the catalog.

| Kind / tool | Payload and boundary |
|---|---|
| `hardware_port_connect` | `hardwarePath`, `partnerHardwarePath`: two exact port device items from `network.ports`. Both ports must be free; `NetworkPort.ConnectToPort`, then forward and reverse `ConnectedPorts` must show the link. Alternative partners (tool changers) are not supported. A whole cabling list goes in `items` ([below](#profinet-topology-review-and-device-replacement)). |
| `hardware_port_disconnect` | Same payload; the two ports must be linked. `NetworkPort.DisconnectFromPort`, then neither side may list the other. |
| `hardware_replace` | `hardwarePath`, exact installed catalog `typeIdentifier`, optional `acceptLoss: true`, optional `acceptAddressChange: true` with `acknowledgedTags` ([below](#address-changing-replacement)). `DeviceItem.ChangeType` on one pluggable module in a rack; built-in and software-bearing items are refused. |
| `hardware_transfer_area_create` | `hardwarePath` (an I-device interface), `name`. `TransferAreaComposition.Create(name, TransferAreaType.CD)`: one controller-device transfer area; TIA chooses its direction, lengths and local addresses, which the readback and `network.transferAreas` report. A name already used on the interface (ignoring case) is refused as `ObjectExists`, a non-I-device item as `UnsupportedCapability`. |
| `hardware_transfer_area_delete` | Same payload; `TransferArea.Delete` on the area with that exact name (`ObjectNotFound` otherwise). Program references to its addresses are checked only by the device compile. |
| `hardware_gsd_export` | `hardwarePath`, `designation`, optional `description`. The item must be a PROFINET interface whose `InterfaceOperatingMode` includes `IoDevice` (set `"IoController, IoDevice"` with `hardware_attributes`); V21 offers `GsdExportProvider` on every device item but exports only from an I-device interface, so other items are refused as `UnsupportedCapability` and only I-device interfaces report `gsdExportAvailable`. Calls `GsdExportProvider.Export` into a fresh directory under the export artifacts and returns every produced file (up to 32) with its SHA-256. The GSD content is not validated. |

The five kinds use the configured-hardware preservation described above. Port kinds add
the port links of every port to the manifest; a port change may alter only the two selected
link entries. Every manifest also holds the transfer areas of each I-device interface; a
transfer-area change may add or remove only the named area of the selected interface. Compilation and the whole-project checkpoint are mandatory.

V21 offers no compatibility check before `ChangeType`. The `hardware_replace` preview
records `inventoryBefore`: the addresses (with owners) and child items of the module's
subtree. After the write, every address must keep its I/O type, start, owners and at
least its length, and every child path must remain; otherwise the change fails with
`MutationVerificationFailed` and the checkpoint must be restored, unless the payload set
`acceptLoss: true`. Name, slot and container must stay. The subtree's channels, attributes
and children may follow the new type; everything outside it, port links included, must
stay exact even with `acceptLoss`. The readback records the before/after inventory.

`ConnectedPorts` is documented in V21 as "internal use only"; the bridge relies on it for
readback.

Observed natively on a CPU 1511-1 PN V4.1 (28 October 2026): a new I-device fails the device
compile ("There is no IO-controller/device address assignment") until it has a transfer area, so
set the mode with `hardware_attributes` and `compile: false`, then create the area; that change's
checkpoint saves the mode. TIA adds the system constant `Local~PROFINET_interface_1~IODevice`
(`Hw_Device`) with the I-device mode and one `Hw_SubModule` constant per area
(`Local~PROFINET_interface_1~<area name>`). A new CD area gets direction `LocalToPartner`, one
byte in each direction, the next free output byte as local address and position numbers from 1000. Switching the
interface back to `IoController` with `hardware_attributes` removes its transfer areas and these
constants; that kind has no transfer-area preservation check. The interface's
`CalculatedBandwidthForCyclicIoData` is computed at the device compile and not saved.

## PROFINET topology review and device replacement

With "Support device replacement without exchangeable medium" switched on at an IO
controller's PROFINET interface, the hardware compile warns, per IO device, that the
function "cannot be used for device '...' without configuring the topology". There are
two ways out: configure the port interconnections of those devices, or switch the option
off. Three routes cover the review and both fixes; the decisions are in
[`PnTopologyRules.cs`](../../src/TiaMcp.Openness.V21/PnTopologyRules.cs) with offline
checks in `tests/TiaMcp.HardwareEngineering.Tests/PnTopologyChecks.cs`.

**Review: `hardware_inspect` with `topology: true`.** `hardwarePath` selects the IO
controller: its PROFINET interface, its CPU item or its device; exactly one interface with
an IO system must lie there (`AmbiguousTarget` lists them otherwise). The result's
`topologyReview` holds:

- `controller`: interface path, IO systems, its ports with partners, and for
  `DeviceReplacementWithoutExchangeableMedium` and `OverwriteDeviceNames` whether the
  interface declares them, whether they are writable and their value; `deviceReplacement`
  is `enabled`, `disabled`, `notDeclared` or `unreadable`.
- `devices`: every IO device interface of those IO systems with its ports, configured
  partner ports (native `ConnectedPorts`), `freePorts`, `hasConfiguredPartner`,
  `reachableFromController` (a chain of configured links, through the ports of each
  interface, joins it to the controller interface) and a `verdict`.
- `otherInterfaces`: interfaces outside the IO systems that the links reach (switches,
  other controllers), `summary` counts, and `remedies` when a device would warn.

| Verdict | Meaning |
|---|---|
| `wouldWarn` | Device replacement is enabled and no port of the device has a configured partner. This is the field finding the compile warning reports. |
| `unverified` | The device has partners, but no chain of links reaches the controller. Whether the compile accepts this is not known offline. |
| `configured` | A chain of configured links joins the device to the controller. |
| `notApplicable` | Device replacement is disabled; the topology is listed for review only. |
| `unknown` | The controller interface does not declare the attribute, or it did not read. |
| `incomplete` | A partner port did not resolve to a project item, or the bounded walk (1024 interfaces) stopped first. `summary.complete` is then false. |
| `noPortsListed` | The device's interface lists no ports (`NetworkInterface.Ports`), for example if its ports sit on a bus adapter the interface does not list. No prediction; counted as incomplete. |

The verdict mirrors the compile warning from configured data; it does not read whether an
IO device's GSD supports device replacement (such a device may not warn), and the device
compile stays the authority. `maxItems` does not apply in this mode, and `compact: true`
with `topology: true` is refused (`InvalidRequest`).

**Cabling list: `hardware_port_connect` with `items`.** One change connects a reviewed
list of links under one checkpoint, one device compile and one save:

```json
{
  "kind": "hardware_port_connect",
  "payload": { "items": [
    { "device": "Plc_1", "port": "PROFINET interface_1/Port_2", "partnerDevice": "Valves_1", "partnerPort": "Port_1" },
    { "device": "Valves_1", "port": "Port_2", "partnerDevice": "Encoder_1", "partnerPort": "Port_1" },
    { "hardwarePath": ".../items/Port_2", "partnerHardwarePath": ".../items/Port_1" }
  ] }
}
```

Each end is an exact port path or a `device` plus `port`. `device` is the device (station)
name or the name of an item above the port's interface, such as the IO device's head module
that the editor shows; `port` is the port item's name or `interface/port`. Exactly one port
must match (`ObjectNotFound` lists the device's ports, `AmbiguousTarget` asks for the
interface). The worker records each resolved path in its item, and apply refuses with
`PreviewStale` when a name resolves elsewhere by then. Before anything is written, the list
is refused when a link joins a port to itself, a port appears in two links (as either end,
so A–B listed again as B–A is caught), a port already has a partner (disconnect it first with
`hardware_port_disconnect`), an item is not a port (`UnsupportedCapability`) or a path is
unknown. Apply repeats these checks against the project as it is then, connects the links in
order with forward and reverse `ConnectedPorts` readback each, and reads every link back once
more after the last (readback role `port-links`). The configured-hardware preservation allows
exactly the listed links to appear. At most 100 links; `hardware_port_disconnect` takes no
`items`. Port options, cable data and alternative partners stay unchanged.

**Switch the option: `hardware_attributes`.** `DeviceReplacementWithoutExchangeableMedium`
and `OverwriteDeviceNames` ("Permit overwriting of PROFINET device names") are writable on
the IO controller's PROFINET interface item:

```json
{ "kind": "hardware_attributes",
  "payload": { "hardwarePath": ".../items/PROFINET interface_1", "attributes": { "DeviceReplacementWithoutExchangeableMedium": false } } }
```

Both are V21 dynamic attributes, `System.Boolean` and ReadWrite on the CPU 1511-1 PN and
CPU 1214C interfaces in the captured [capability profiles](#module-capability-profiles)
(`contracts/hardware-catalog-profiles.v1.json`); the public XML documentation does not list
dynamic attribute names. The request is refused on an item without an IO controller
(`UnsupportedCapability`), for a non-boolean value, and for `OverwriteDeviceNames: true`
while device replacement is or becomes off (the editor offers it only beneath that option).
Native write access, the profile and the typed readback still apply, and the change compiles
every device. Other names, F-parameters among them, stay outside the allowlist. Neither
attribute has been written natively yet; the preview says so, and
[TODO](../TODO.md) lists the native checks.

## Shared devices

V21 Openness exposes a shared device in two ways, and the bridge reviews both. The
[hardware runner](../../scripts/qualify_hardware_changes.py) applied both natively and persisted them across a reopen
(`local.hardware_changes.topology.20261101`, [record](../verification/hardware-topology-20261031.md)), and the restore slice
(`local.hardware_changes.topology_restores.20261101`) applied the shared assignment under the preservation rules below and
restored it and `OutsideOfProject`. The refusal slice (`local.hardware_changes.refusals.20261102`, [record](../verification/hardware-refusals-20261102.md)) applied and
restored the `sharedDevice` disconnect, refused a PLC-to-PLC access and configured the other side of `OutsideOfProject` in a
second project.

- **Several PLCs of one project.** An IO-device interface has several `IoConnector`s (four on the IM 155-6 PN ST V6.4).
  `network_io_assign` with `sharedDevice: true` connects a further, unassigned connector to another PLC's I/O system while
  the other connectors stay assigned; one connector per PLC. The bridge records the PLC items of the other assigned
  connectors as `sharedAddressControllerOwnerPaths` (refused when supplied without `sharedDevice`, overwritten with it).
  A connection also names `sharedSubmodules` (1 to 64 exact items of the station) whose `SharedDeviceAssignmentTarget` becomes
  the selected PLC item in the same change: V21 compiles a further IO controller only with a submodule of its own ("Connected PLCs
  must have at least one assigned submodule as a shared device"). Each must own I/O addresses itself or through a subitem, not be
  assigned to the selected PLC yet, and declare the target writable natively and in its capability profile; the preview lists
  each target before and after. Preservation adds every item's shared-device attributes: inside those subtrees every I/O address
  ends owned by exactly the selected PLC with its I/O type and length (its start moves into that PLC's address space) and a
  target may only become the selected PLC; each named item must move its target and at least one address; every other row,
  owners and targets included, stays exact. `disconnect: true` with `sharedDevice` removes one PLC again. V21 fails the
  device compile of a submodule left assigned to the leaving PLC ("An attempt was made to compile a submodule that is not
  assigned"), so the disconnect names in `sharedSubmodules` every item assigned to that PLC (refused when one is missing or
  another is named) and they go to the one remaining PLC in the same change, before the connector leaves. With several remaining PLCs,
  `remainingOwnerPath` names the one that takes them (the PLC item of another assigned connector; refused without it); the preview lists their targets, and preservation applies the connection's rule with the
  remaining PLC as the new owner. With no item assigned to the leaving PLC, `sharedSubmodules` is refused and each station
  address keeps at most one owner among the remaining PLCs. Without `sharedDevice`, a further assigned connector is
  `UnsupportedCapability`; the generated server contract (`expectedServerModule`) belongs to the first assignment only.
- **Per-module access.** V21 keeps `SharedDeviceAccessType` (`Unknown`, `OutsideOfProject`, `PLC`) read-only and derives it
  from `SharedDeviceAccessConfigured` and the device item in `SharedDeviceAssignmentTarget`, both writable on every item of an
  IO device. `hardware_shared_device_access` takes `accessType` `PLC` with `assignmentTargetPath` (the PLC item of one of the
  station's I/O systems) or `OutsideOfProject` (clears `SharedDeviceAccessConfigured`), on one module or submodule of an
  assigned IO device. Stations holding PLC software are refused, and so is a direct move from one PLC of the station to
  another (`UnsupportedCapability`; set `OutsideOfProject` first). The bridge records the PLC items of the
  station's I/O systems as `addressControllerOwnerPaths`; the module and its subitems may take the requested access (each
  input either unchanged or the value the access gives). Address ranges keep their I/O type, start and length with at most one
  owner among those PLCs, except that `OutsideOfProject` releases the subtree's addresses and `PLC` brings them back owned by
  the target. Optional `externalIoControllers` (1 to 32, with
  `OutsideOfProject`) also sets `NumberOfExternalIoControllers` of the station's one assigned interface in the same change, which
  TIA may require once a module is accessed outside the project; with it, a module already outside the project may change only
  that count. Module copies (`SharedDeviceCopyOfModule`) are not configured. The other project is configured with the same
  kinds: its own CPU assigns the same station, takes the module the first project released and sets the others
  `OutsideOfProject`; V21 checks nothing across projects, so keeping both sides consistent is the caller's work (the refusal
  slice compares the two stations).

V21 has no per-module controller selection in one project beyond these attributes; which PLC owns a module after a second
assignment is what TIA decides, and the readback reports it.

## Media redundancy (MRP)

`network_mrp_set` takes `hardwarePath` (a PROFINET interface), `role` (`NotInRing`, `Manager`, `Client`, `ManagerAuto`),
optional `domainName` and optional `createDomain: true`. It writes `MediaRedundancyRole` where V21 carries it: on the interface
item itself (the CPU 1511-1 PN, IM 155-5 PN ST and IM 155-6 PN ST interfaces of the 31 October discovery pass expose it there and
no `MrpInstancesOwner`), or on the interface's one MRP instance. With `domainName` it adds the interface to that MRP domain of its subnet
(`MrpDomainOwner.MrpDomains`, `MrpDomain.DomainParticipants.Add`); `createDomain` creates it first and refuses an existing
name, an absent one without it is `ObjectNotFound`. An unchanged role and domain is refused, and so is a role other than
`NotInRing` on an interface with fewer than two ports or an instance without both `RingPort1` and `RingPort2`; an interface with
neither the attribute nor an instance (the single-port CPU 1214C) is `UnsupportedCapability`. The domain readback is the subnet
domain whose `DomainParticipants` include the interface. V21 offers no participant removal, so an interface leaves a domain only by joining another one.

`RingPort1`/`RingPort2` are read-only in V21 and stay the TIA defaults (Port_1 and Port_2). The ring itself is the port
topology: set the roles first, then close the ring with `hardware_port_connect`; a ring without one manager fails the device
compile. V21 compiles a ring role only while each of the interface's ports links to another ring port ("Ring port ... is
connected to port ..., which is not a ring port"), so set the roles while the members' ports are unlinked or linked to each other;
prepare refuses a role that would leave a linked port pair with one ring port and one other port (`NetworkPrerequisite`; a partner
port is a ring port when it declares `RingPort` true). Preservation adds every interface's MRP instances (name, domain, role, ring ports) and its subnet's MRP domain names to
the manifest; only the selected instance's role and domain may change, and only `createDomain` adds its domain name. MRP domain attributes (`IsDefault`, `ManagerOutsideOfProjectActive`), domain
deletion, MRP interconnection and MRPD are not reviewed, and no MRP telegram is observed. The topology run applied and
persisted the domain and all three roles and restored the second CPU's join and `ManagerAuto`; the restore slice
(`local.hardware_changes.topology_restores.20261101`) restored the `createDomain` manager and the IM 155-5 PN ST client. The
refusal slice (`local.hardware_changes.refusals.20261102`) refused the port-link rule natively both ways.

## Address-changing replacement

`hardware_replace` with `acceptAddressChange: true` admits a new type whose address ranges move or resize. Because V21
reveals the new addresses only after `ChangeType`, preparation lists every tag in every software scope (PLC root, software
units, safety units) of the owning PLCs whose absolute address overlaps one of the module's current ranges (`addressImpact.referencedTags` in the preview) and refuses
with `AddressReferenced` unless `acknowledgedTags` names exactly those tag paths. After the write each address must keep its
item, I/O type and owners (`acceptLoss` still governs lost addresses and children); the readback
`hardware-replace-inventory` adds `addressMap` (old and new range per item and I/O type) and `changedReferencedTags` (the
referenced tags whose range moved, with the new range). Tag addresses are not rewritten. Absolute `%I`/`%Q` accesses in program
code are not searched, and the device compile does not flag one that now points elsewhere.

## Module capability profiles

[`contracts/hardware-catalog-profiles.v1.json`](../../contracts/hardware-catalog-profiles.v1.json)
([schema](../../contracts/hardware-catalog-profiles.v1.schema.json)) holds one profile per exact `typeIdentifier`: catalog
article, firmware, type name and path, module kind, every item of its subtree with each attribute's native access mode and
probed value type, address lengths, channels with their attributes, interface nodes and ports, and the `CanPlugNew` outcome
at slots 1-4 of each probed rack type. Values are never recorded. Row paths are relative to the module and write `{module}` for
a segment equal to the module's own name (TIA names a built-in submodule after its module), so one profile serves every
instance name. An `OrderNumber:` identifier names its firmware; a versionless `System:` or `GSD:` identifier has one profile per
`firmwareVersion` (the runner records the item's own `FirmwareVersion` attribute value), applied only when the item's attribute
equals it. A write to such a type whose firmware matches none of its profiles, or cannot be read, is refused
(`AttributeNotWritable`) rather than left unchecked. The hardware runner writes
`profiles.json` for every type its native run creates, merging every snapshot that shows a type (an attribute declared only in
some states still enters); a curated run fills the contract. It holds the operator-installed I-device GSD head (captured by the
refusal slice, keyed by its `FirmwareVersion` V4.1) and the 13 profiles of
`local.hardware_changes.topology.20261101`, whose own worker still bundled an empty contract; the restore slice
(`local.hardware_changes.topology_restores.20261101`) ran the profile refusal and the `hardware_catalog_search` link below on a
worker that bundles them.

`hardware_catalog_search` names an entry's profile in `profile` (`contracts/hardware-catalog-profiles.v1.json#<typeIdentifier>`,
else null); a versionless entry is matched by type alone, since its catalog version is no firmware (a GSD entry shows its file
name). When the nearest item at or above the written one has a profile, `hardware_attributes`,
`hardware_channel_attributes` and `hardware_shared_device_access` refuse an attribute that profile does not declare writable on
the written item's row (`AttributeNotWritable`; a channel's hardware interrupt OB link, declared only while its flag is on, keeps its native check), on top of native
access and the bridge allowlists. Plug rules are observations in the run's final configuration, not a placement rule set.

GSD devices need a GSD file installed in the TIA hardware catalog. V21 Openness offers no installation route (only
`HardwareCatalog.Find` and the I-device `GsdExportProvider.Export`), so a GSD device enters only after an operator installs
the file in TIA; `hardware_add` then takes its `GSD:` type identifier and the other kinds apply. One-time manual step for the
hardware runner: export the I-device GSD with `scripts/qualify_gsd_export.py` (designation `TiaMcpIDevice`; the run's
`hardware_gsd_export` artifact holds the GSDML file), then in TIA Portal open Options > Manage general station description
files (GSD), select that folder and install it. The runner then adds the device, assigns it to the second CPU and compiles; without
it the run records `gsdNotInstalled`, as `local.hardware_changes.topology.20261101` did: the GSD step is not exercised.

`scripts/qualify_hardware_changes.py --slice restores` is the short native run for the profile gates and the topology restores:
on a build that bundles the contract, the catalog search must name a profile and a write the profile does not declare must be
refused by it, and the shared assignment, `OutsideOfProject`, the `createDomain` manager and the IM 155-5 PN ST client are each
applied and restored (`local.hardware_changes.topology_restores.20261101`).

`--slice refusals` runs the native refusals and paths the other runs lack: the MRP port-link rule both ways, a PLC-to-PLC
shared access, a channel write and a versionless (GSD head) write that their profiles refuse, the `sharedDevice` disconnect, an
address change that moves the start and a second owned scratch for `OutsideOfProject`
(`local.hardware_changes.refusals.20261102`, [record](../verification/hardware-refusals-20261102.md)).

## Preservation manifest identity checks

Configured hardware preservation comparison now refuses absent manifests/payloads,
non-object rows, missing/non-string/empty/control-bearing paths, duplicate exact
paths and missing selected identities. It never filters malformed rows out of the
comparison. Legitimate ordering differences and case-distinct exact paths remain
preserved. The shared guard covers plug/move/channel/address, I/O assignment, port link and replacement
verification; recovery still uses the existing exact manifest comparison.

[Portable regression evidence](../verification/hardware-manifest-20261016.md)
includes the retained native V21 server fixture, but does not qualify a newly built
native worker. Broader communication connection engineering is tracked separately
in the [D08 plan](../plans/expansion-plans/communication-connections.md).

### Same-named sibling items in the preservation manifest

Sibling device items may share a name (several identical submodules of a PROFINET GSD device, a PC station's CP and its application), and so a canonical hardware path. The preservation manifest gives each such sibling a unique row path with `[n]` (1-based, native order), as `device_inventory` does; its descendants follow that path, and the row keeps `canonicalPath`. Owner references in the manifest use the row path. The manifest is checked at prepare, before anything is written:

- a manifest without unique, nonempty, control-free row paths refuses with `HardwarePreservationUnavailable`;
- a payload path that names same-named siblings, or an item below one of them, refuses with `AmbiguousTarget` and lists the `[n]` rows: change routes select hardware by canonical path and cannot tell them apart, so rename the siblings in TIA Portal first;
- `hardware_plug` under a name the container already holds refuses with `ObjectExists` (best effort: whether V21 lets a plugged module take a sibling's name is not verified natively).

A same-named sibling that a change adds or removes renumbers its group, so the comparison after the write reports the renumbered rows and fails closed.

## Configured communication connections

`connection_inspect` reads `CommunicationManagement.Connections` of every hardware
item that exposes the service, or of one exact `hardwarePath`. It returns S7, TCP,
UDP, ISO, ISO-on-TCP, FDL, PtP and HMI connections as exposed by the installed V21
`Siemens.Engineering.HW.CommunicationConnections` types:

- `owners`: the hardware paths whose connection tables were read. Use one of them as
  `hardwarePath` for the `connection_*` change kinds.
- `reviewSnapshot`: a ready `before`/`after` snapshot for a
  [connection review](../reference/connection-review.md). Each row has `id`
  (owner path + `/connections/` + `LocalConnectionName`), `origin: "engineering"`,
  `protocol`, `local`/`partner` endpoints and `properties`.
- Endpoint `ownerPath` is the native `LocalTarget`/`PartnerTarget` device item,
  `interfacePath` the device item owning the `LocalInterface`/`PartnerInterface` node.
  Both come from native object equality; an unset, unreadable or unresolved endpoint
  is `null` with a `reason`.
- `properties` holds every public typed property of the connection type, such as
  `ConnectionType`, `IsValid`, `LocalConnectionName`, `LocalConnectionId`, ports,
  TSAPs and establishment flags. Interface nodes appear with `nodeName`, `nodeId` and
  `interfacePath`.

`maxItems` bounds the rows; `completeness.truncated` reports truncation. The
snapshot claims `connectionsComplete` only for an untruncated whole-project read
without warnings. Program-created connection descriptions, HMI software connection
objects and consumers are not read, so `consumersComplete` is always false. A review
`id` longer than 256 characters is rejected by `connection_review`.

The prepared kinds `connection_create`, `connection_delete` and `connection_set`
([payloads](engineering-workflows.md)) use the same owner table. Each requires a
checkpoint and a whole-project device compile, refuses a changed owner table at
apply time and verifies that every other connection of the owner reads back
unchanged. Partner-side counterparts are not read back.

These routes are verified for S7 and TCP connections (`local.connection_changes.20261028`);
resource, capacity and runtime communication are not assessed.

## Supplied connection comparison without Siemens

Use [connection review](../reference/connection-review.md) to retain supplied
before/after connections against a saved project review, compare explicit mappings
and navigate declared consumers. Captured hardware ancestry is distinguished from
native endpoint ownership; resource rules and communication are not assessed.
