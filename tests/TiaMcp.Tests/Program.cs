using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;

namespace TiaMcp.Tests;

internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        PackageStorage.LockWait = TimeSpan.FromMilliseconds(250); // Contention checks hold a store lock past this short bound.
        if (args.Contains("--fake-worker")) return await FakeWorker.RunAsync(args);
        if (args.Length == 2 && args[0] is "--handoff-server" or "--handoff-client") return await AddInReceiverTests.Child(args[0], args[1]);
        if (args.Length == 1 && args[0] == "--identity-child") { Console.WriteLine("ready"); Console.ReadLine(); return 0; }
        if (args.Length == 2 && args[0] == "--verify-worker")
        {
            try
            {
                WorkerSafetyGuard.Verify(args[1]);
                Console.WriteLine("PASS Compiled worker keeps discovery/attachment descriptors disposal-free, isolates closure of its own qualification Portal and contains no Classic GraphicList.Export call, no Siemens.Engineering.Safety call beyond reads, login, logoff, printout and F-I/O status block generation (no call that sets or revokes a safety password or writes a safety setting) and no cross-reference UnderlyingObject read outside the two text-guarded helpers (no ReferencedAs read at all), and reaches drive RAM-to-ROM and parameter upload only from their one reviewed operation each, with no drive factory reset and no online drive Security read. No Siemens assembly was loaded.");
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("FAIL Worker process-lifetime safety guard" + Environment.NewLine + exception);
                return 1;
            }
        }
        var typedGraphicalOnly = args.Length == 1 && args[0] == "--typed-graphical";
        var bridgeOnly = args.Length == 1 && args[0] == "--bridge-only";
        var registrationOnly = args.Length == 1 && args[0] == "--openness-registration";
        var ownerOnly = args.Length == 1 && args[0] == "--addin-owner-only";
        var handoffOnly = args.Length == 1 && args[0] == "--addin-handoff-only";
        var receiverOnly = args.Length == 1 && args[0] == "--addin-receiver-only";
        if (args.Length != 0 && !registrationOnly && !typedGraphicalOnly && !bridgeOnly && !ownerOnly && !handoffOnly && !receiverOnly)
        {
            Console.Error.WriteLine("Usage: TiaMcp.Tests [--verify-worker PATH | --openness-registration | --typed-graphical | --bridge-only | --addin-owner-only | --addin-handoff-only | --addin-receiver-only]");
            return 2;
        }

        (string Name, Func<Task> Run)[] tests =
        [
            ("Openness missing registration and other installations are distinguished", OpennessRegistrationTests.MissingAndOtherInstallations),
            ("Openness timestamp and hash changes are diagnosed independently", OpennessRegistrationTests.TimestampAndHashAreIndependent),
            ("Openness valid duplicate wins over stale identities", OpennessRegistrationTests.ValidDuplicateWins),
            ("Openness malformed saved path is not trusted", OpennessRegistrationTests.MalformedPathIsNotTrusted),
            ("Openness absent worker inspection has no side effects", OpennessRegistrationTests.MissingWorkerDoesNotThrow),
            ("Add-In receiver survives actual process crash and unread completion without replay", AddInReceiverTests.ExchangeAndCrash),
            ("Add-In receiver refuses actual same-user impostors and malformed bounded frames", AddInReceiverTests.ImpostorAndMalformed),
            ("Add-In receiver bounds connections deadlines and disconnect consumption", AddInReceiverTests.CapacityDeadlineAndDisconnect),
            ("Add-In receiver retains interrupted consumption after actual peer exit", AddInReceiverTests.PeerExit),
            ("Add-In handoff completion survives lost replies and restart without replay", AddInHandoffTests.CompletionAndRestart),
            ("Add-In handoff binds owners and consumes cancellation or changed context", AddInHandoffTests.OwnerAndCancellation),
            ("Add-In handoff uses monotonic expiry and bounds pending requests and retention", AddInHandoffTests.ExpiryAndLimits),
            ("Add-In handoff retains failed publication and refuses changed artifacts", AddInHandoffTests.PublicationAndTamper),
            ("Add-In handoff rejects malformed inputs unavailable authority and competing owners", AddInHandoffTests.InvalidInputsAndAuthority),
            ("Add-In handoff enrollment binds the owner's Add-In loader and keeps stale-context and one-use refusals", AddInEnrollmentTests.BindsOwnerLoader),
            ("Add-In handoff enrollment pins the published assembly and configuration identities", AddInEnrollmentTests.PinnedHashes),
            ("Add-In handoff enrollment file is exact", AddInEnrollmentTests.FileIsExact),
            ("Add-In handoff enrollment reads the actual Windows parent process", AddInEnrollmentTests.ActualParentLookup),
            ("Add-In owner retains exact OS identity and disposal never kills", AddInOwnerTests.ProcessIdentity),
            ("Add-In owner refuses exited changed and unavailable identities", AddInOwnerTests.Refusals),
            ("Add-In owner context cannot accept caller identity or imply producer authentication", AddInOwnerTests.Context),
            ("Manifest publication creates and replaces exact saved bytes", ManifestPublicationTests.SuccessfulPublication),
            ("Manifest publication retries actual Windows source and destination locks", ManifestPublicationTests.ActualWindowsLocks),
            ("Manifest publication bounds permanent denial and preserves originals", ManifestPublicationTests.BoundedErrors),
            ("Manifest publication refuses state drift unknown outcomes and interruption", ManifestPublicationTests.DriftAndUnknownOutcomes),
            ("Manifest publication rejects unsafe paths and new junctions", ManifestPublicationTests.UnsafePathsAndLinks),
            ("Failed upload commit preserves receiving state and exact recovery bytes", ManifestPublicationTests.UploadFailureAndRecovery),
            ("Manifest serialization failure is never replayed", ManifestPublicationTests.SerializationIsNotRetried),
            ("PLC compile-only admission refuses mutation payload and ambiguous target", PlcCompilationTests.Admission),
            ("PLC compiler preserves exact target and original error diagnostics", PlcCompilationTests.Diagnostics),
            ("PLC compiler journal precedes single dispatch and lost outcomes never replay", PlcCompilationTests.DispatchFailure),
            ("Shared compiler scope matches independently authorized devices before dispatch", DeviceCompilationTests.AuthorizedScope),
            ("Shared device hardware identities cover remote groups and refuse ambiguity", DeviceCompilationTests.HardwarePaths),
            ("Shared device hardware bounds stop before any compiler dispatch", DeviceCompilationTests.HardwareBounds),
            ("Shared compiler diagnostics retain errors and explicit count depth bounds", DeviceCompilationTests.DiagnosticBounds),
            ("Device compilers retain exact paths across duplicate display names", DeviceCompilationTests.ExactPaths),
            ("Device compiler services preflight before any dispatch; devices without one are listed as not compiled", DeviceCompilationTests.ServicesBeforeDispatch),
            ("Device compiler ambiguity and enumeration fail before dispatch", DeviceCompilationTests.AmbiguityAndEnumeration),
            ("Device compiler inventory bounds fail before dispatch", DeviceCompilationTests.Bounds),
            ("Device compiler scope drift cannot establish coverage", DeviceCompilationTests.ScopeDrift),
            ("Device compiler failures retain single dispatch without replay", DeviceCompilationTests.CompilerFailureNeverReplays),
            ("Hardware references bind bounded canonical project membership", TechnologyReferenceTests.HardwareMembership),
            ("Technology/block correspondence uses native equality rather than names", TechnologyBlockMembershipTests.ExactNativeIdentity),
            ("Technology/block correspondence rejects aliases and bounds", TechnologyBlockMembershipTests.AmbiguityAndBounds),
            ("Ambiguous hardware membership cannot produce a resolved reference", TechnologyReferenceTests.AmbiguousHardwareMembership),
            ("A failed hardware walk is reported with its reason and not repeated", TechnologyReferenceTests.FailedHardwareWalkIsReportedOnce),
            ("Reference IDs require exact provider roundtrips", TechnologyReferenceTests.ExactIdentifiers),
            ("Reference provider failures and invalid IDs remain unresolved", TechnologyReferenceTests.FailedProvidersAndIdentityText),
            ("Reference channels require unique native owner compositions", TechnologyReferenceTests.ChannelOwnership),
            ("Reference native read bounds dispose incomplete scans", TechnologyReferenceTests.BoundsAndDisposal),
            ("Reference identifier collisions cannot qualify", TechnologyReferenceTests.IdentifierCollisions),
            ("Reference resolution reaches actual connection attributes", TechnologyReferenceTests.ConnectionIntegration),
            ("Connection services distinguish observed absence failure and unvisited states", TechnologyConnectionTests.ServiceStates),
            ("Connection field errors and projections remain incomplete", TechnologyConnectionTests.FieldsAndProjections),
            ("Connection sensor failures preserve torque observations", TechnologyConnectionTests.SensorFailuresKeepPeers),
            ("Connection budgets precede service and field getters", TechnologyConnectionTests.BudgetBeforeGetters),
            ("Connection complete observations retain distinct slots and paths", TechnologyConnectionTests.CompleteAndAbsentSlots),
            ("Connection attribute failures retain independent field evidence", TechnologyConnectionTests.AttributeFailuresKeepFieldEvidence),
            ("Connection null sensors consume the shared budget", TechnologyConnectionTests.NullSensorsConsumeBudget),
            ("Connection service failures retain independent peers", TechnologyConnectionTests.IndependentFailures),
            ("Connection targets follow the V21 Connect overloads per role", TechnologyConnectionTests.TargetFormsFollowV21Overloads),
            ("Inspection preserves finite scalar and version values", InspectionValueTests.Scalars),
            ("Inspection bounds and validates metadata before getters", InspectionValueTests.MetadataFailures),
            ("Inspection marks incomplete attributes explicitly", InspectionValueTests.IncompleteAttributes),
            ("Inspection bounds cyclic and broad collections", InspectionValueTests.CollectionBounds),
            ("Inspection bounds text without splitting surrogate pairs", InspectionValueTests.TextBounds),
            ("Inspection labels bounded native projections as incomplete identities", InspectionValueTests.NativeProjections),
            ("Inspection excludes sensitive getters", InspectionValueTests.SensitiveGetters),
            ("Inspection does not invoke opaque display methods", InspectionValueTests.OpaqueValues),
            ("Inspection rejects duplicate attribute identities before paging", InspectionValueTests.DuplicateMetadata),
            ("Explorer retains distinct technology child selections and owner ancestry", ProjectModelTests.TechnologyChildSelections),
            ("Technology child inventory preserves exact owner and composition paths", TechnologyChildrenTests.OwnershipAndPaths),
            ("Technology child mutations cannot retarget a same-named peer", TechnologyChildrenTests.OwnerBoundMutation),
            ("Technology child lookup failures cannot certify selection or absence", TechnologyChildrenTests.IncompleteDiscovery),
            ("Technology child traversal shares item and depth bounds", TechnologyChildrenTests.BoundsAndCycles),
            ("Technology child moves change owner-aware fingerprints", TechnologyChildrenTests.FingerprintIncludesChildren),
            ("Technology selection uses exact escaped paths or unique legacy names", TechnologySelectionTests.ExactSelection),
            ("Technology selectors reject malformed and foreign targets before scanning", TechnologySelectionTests.InvalidSelectors),
            ("Technology previews bind legacy names to fixed paths", TechnologySelectionTests.BoundIntent),
            ("Technology selection and fingerprints refuse incomplete scans", TechnologySelectionTests.TraversalBounds),
            ("Technology deletion verifies the selected path without replay", TechnologySelectionTests.DeleteVerification),
            ("Technology fingerprints retain group paths and type identity", TechnologySelectionTests.FingerprintIdentity),
            ("Alarm workbook rows keep exported cell text within row and cell bounds", AlarmWorkbookTests.RowsAndBounds),
            ("Alarm workbook parts reject DTDs", AlarmWorkbookTests.RejectsDtd),
            ("Technology reads exclude sensitive and unknown-access values before getters", TechnologyReadTests.AccessAndExclusions),
            ("Technology reads preserve scalar types and explicit capture errors", TechnologyReadTests.ValuesAndErrors),
            ("Technology parameter capture bounds filtered traversal", TechnologyReadTests.BoundedCapture),
            ("Technology parameter completeness cannot hide exclusions or errors", TechnologyReadTests.Completeness),
            ("Attribute writes require exact access and known types", AttributeWriteTests.AccessAndTypes),
            ("Attribute batches preflight before setters", AttributeWriteTests.BatchPreflight),
            ("Attribute dispatch and typed readback reject drift", AttributeWriteTests.DispatchAndReadback),
            ("Attribute scalars and explicit null declarations roundtrip", AttributeWriteTests.ScalarValues),
            ("Technology writes require exact known read/write access and a current type", TechnologyParameterTests.AccessAndType),
            ("Technology batches preflight every scalar before the first setter", TechnologyParameterTests.BatchPreflight),
            ("Technology dispatch and readback recheck access, identity and type", TechnologyParameterTests.DispatchAndReadback),
            ("Technology supported scalar values round-trip and invalid inputs refuse", TechnologyParameterTests.ScalarRoundtrip),
            ("Null technology values require a unique explicit supported type", TechnologyParameterTests.ExplicitNullType),
            ("Journal directory publication tolerates an actual Windows handle", JournalDirectoryPublicationTests.ActualWindowsHandle),
            ("Journal directory publication is write-through by default and still waits out a held handle", JournalDirectoryPublicationTests.DefaultIsDurableAndRetried),
            ("Journal publication bounds retries and never overwrites or replays", JournalDirectoryPublicationTests.BoundsAndNoOverwrite),
            ("Card moves tolerate transient locks and reconcile without replay", SimulationCardMoveRetryTests.TransientLockAndReconciliation),
            ("Owned PLCSIM routes answer only the offered project-user login, once", SimulationOnlineLoginTests.OnlyTheOfferedProjectUserLoginOnce),
            ("Owned PLCSIM first-use TLS trust pins one authorized certificate per attempt", SimulationTlsPinTests.FirstUsePinsOnlyTheAuthorizedOwnedCertificate),
            ("Owned PLCSIM upload trusts a certificate-less TLS challenge only when authorized, owned and reported NonVerified", SimulationTlsPinTests.WithoutCertificateOnlyForTheAuthorizedOwnedUpload),
            ("Owned PLCSIM upload attempt trusted without a certificate never pins one later", SimulationTlsPinTests.UnauthenticatedAttemptNeverPinsACertificateLater),
            ("Provisioning checkpoint refuses unsaved state and existing destinations", SimulationCheckpointTests.SavedStateAndCollisions),
            ("Provisioning checkpoint and durable receipt precede runtime continuation", SimulationCheckpointTests.ArchiveAndDurableReceiptPrecedeContinuation),
            ("Card move retries retain deadlines and never replay other operations", SimulationCardMoveRetryTests.BoundsAndNoNativeReplay),
            ("Access-denied card moves record attempt timing, HRESULT and holder queries", SimulationCardMoveRetryTests.AccessDeniedRowsCarryTimingHResultAndHolderQueries),
            ("An open file below the card refuses its move and the probe names the holder", SimulationCardLockHoldersTests.OpenFileBelowCardRefusesMoveAndIsNamed),
            ("Discovery retains nonempty snapshots and requires repeated absence", SimulationDiscoveryWaitTests.TransientEntriesAndStableAbsence),
            ("Discovery never accepts persistent devices or late empty snapshots", SimulationDiscoveryWaitTests.PersistentDevicesAndLateSnapshots),
            ("Discovery guard, read and evidence errors are not retried", SimulationDiscoveryWaitTests.GuardAndReadFailuresNeverRetry),
            ("Runtime Manager placeholder exclusion is exact and narrow", SimulationDiscoveryWaitTests.RuntimePlaceholderIsExactAndNarrow),
            ("Runtime Manager placeholder baseline is short-lived and session-bound", SimulationDiscoveryWaitTests.RuntimePlaceholderBaselineLifetime),
            ("Simulator admits Softbus and existing TCP/IP single-adapter instances only", SimulationNetworkAdmissionTests.SoftbusAndSingleAdapterAdmission),
            ("Simulator refuses mode switches and unknown network values", SimulationNetworkAdmissionTests.ModeSwitchesAndUnknownValuesRefuse),
            ("An empty TCP/IP CPU without an IP qualifies for the bootstrap address", SimulationNetworkAdmissionTests.EmptyStartupEndpointRecognition),
            ("TCP/IP provisioning decides its target by address, or by MAC once the budget is spent", SimulationNetworkAdmissionTests.RuntimeTargetFromDiscoverySamples),
            ("Only TCP/IP retries GoOnline, once, before any callback or credential use", SimulationNetworkAdmissionTests.GoOnlineRetryOnlyBeforeAnyCallbackInTcpIp),
            ("Simulator worker never assigns network mode, adapters or IPs", SimulationNetworkAdmissionTests.WorkerNeverAssignsNetworkMode),
            ("Runtime and Test Suite writes to a TCP/IP instance must route through the PLCSIM adapter", SimulationNetworkAdmissionTests.WritesRouteThroughThePlcsimAdapter),
            ("Simulator capture modes are bounded before runtime access", SimulationRuntimeControlTests.CaptureModesAreBounded),
            ("Simulator time requests are bounded, finite and explicit UTC", SimulationRuntimeControlTests.TimeBoundsAndUtc),
            ("Simulator events map to the exact V8 enum codes", SimulationRuntimeControlTests.EventsMapToV8Codes),
            ("Simulator events refuse malformed requests before any runtime call", SimulationRuntimeControlTests.EventsRefuseBeforeTheRuntimeCall),
            ("Simulator storage retrieve accepts only an unchanged own archive", SimulationRuntimeControlTests.ArchiveRetrieveNeedsOwnUnchangedArchive),
            ("Simulator I/Q/M area access is bounded before any runtime call", SimulationRuntimeControlTests.AreaAccessIsBoundedBeforeTheRuntimeCall),
            ("Simulator signal batches carry primitive values with distinct written symbols", SimulationRuntimeControlTests.SignalBatchesCarryPrimitiveValues),
            ("Symbolic simulator writes refuse a symbol whose tag-list area is Output", SimulationRuntimeControlTests.SymbolicOutputWritesAreRefusedByTheirTagListArea),
            ("Simulator storage pruning deletes only unregistered receipt-backed storage and unchanged archives", SimulationRuntimeControlTests.StoragePruneNeverTouchesLiveOrForeignStorage),
            ("PLCSIM network-mode switch refuses without acknowledgement, on a stale or unknown mode and with registered instances", SimulationNetworkModeSwitchTests.RefusesBeforeAnyChange),
            ("PLCSIM network-mode switch is a no-op on the current mode and sets only when every rule holds", SimulationNetworkModeSwitchTests.SetsOnlyWhenEveryRuleHolds),
            ("PLCSIM network-mode switch reports a readback mismatch and a remediation per setter error", SimulationNetworkModeSwitchTests.ReadbackAndFailuresAreReported),
            ("Simulator symbols take the tag-list spelling whatever their quoting", SimulationRuntimeControlTests.SymbolsTakeTheTagListSpelling),
            ("Simulator observation event times are explicit UTC", SimulationRuntimeControlTests.EventTimesAreUtc),
            ("Simulator state changes, writes, scenario writes, time, event, storage, batch and area writes require an owned instance, symbolic writes refuse outputs first", SimulationRuntimeControlTests.WritesRequireAnOwnedInstance),
            ("OPC UA server settings map pinned native attributes and payload forms", OpcUaServerSettingsTests.PinnedFieldsAndPayloadForms),
            ("OPC UA server settings refuse bad values and stale expectations", OpcUaServerSettingsTests.RefusesBadValuesAndStaleExpectations),
            ("Project reviews survive restart and reject tampering", ProjectReviewStoreTests.PersistenceAndTamper),
            ("Project reviews preserve native content and direct impacts", ProjectReviewStoreTests.ContentAndImpact),
            ("Project reviews retain incomplete coverage and exact copy identity", ProjectReviewStoreTests.CoverageAndCopyIdentity),
            ("Project reviews search native tokens and report bounded health findings", ProjectReviewStoreTests.SearchHealthAndBounds),
            ("Imported reviews retain exact bytes and survive upload release", ProjectReviewStoreTests.ImportedReviewPersistence),
            ("Project reviews make a degraded block capture visible", ProjectReviewStoreTests.DegradedCaptureIsVisible),
            ("Real-PLC downloads answer only from explicit acknowledgements", PhysicalDownloadRulesTests.AnswersOnlyFromAcknowledgements),
            ("Real-PLC failures say when TIA raised no online challenge", PhysicalDownloadRulesTests.NoChallengeNoteOnlyAfterAConnectAttempt),
            ("Project review compare ignores volatile metadata timestamps", ProjectReviewStoreTests.VolatileMetadataIsNotAChange),
            ("Project folder manifest changes when a saved project file changes", ProjectReviewStoreTests.ProjectFolderManifestTracksSaves),
            ("Imported reviews reject forged signatures and malformed identity", ProjectReviewStoreTests.ImportedReviewValidation),
            ("Imported reviews serialize publication and preserve virtual endpoints", ProjectReviewStoreTests.ImportedReviewPublication),
            ("Supplied type reviews compare XML and retain exact alarm dependencies", ProjectReviewTypeTests.ContentAndImpacts),
            ("Supplied type reviews retain unknown content and scope boundaries", ProjectReviewTypeTests.CoverageAndScope),
            ("Supplied type reviews reject ambiguous selectors and forged content", ProjectReviewTypeTests.IntakeValidation),
            ("Project reviews reject unsafe XML and mismatched identities", ProjectReviewStoreTests.UntrustedInputs),
            ("Library journals atomically preserve records and reject tampering", LibraryJournalStoreTests.AtomicRecordsAndTamper),
            ("Library type creation takes one or 1..100 distinct document names", LibraryJournalStoreTests.CreateTypeDocumentNamesAreBounded),
            ("Library durable claims forbid mutation replay", LibraryJournalStoreTests.DurableClaimNoReplay),
            ("Library journals hold a 1,000-version closure and refuse above 32 MiB", LibraryJournalStoreTests.LargeClosureJournalFits),
            ("Library recovery intent and outcome survive restart", LibraryJournalStoreTests.RecoveryOutcomeSurvivesRestart),
            ("Library journals keep native timestamps and their preview hash", LibraryJournalStoreTests.NativeTimestampKeepsPreviewHash),
            ("Project model preserves independent native/virtual hierarchy and exact selection", ProjectModelTests.HierarchyAndExactSelection),
            ("Project model cursors bind filters, lifetime and session", ProjectModelTests.CursorLifetimeAndSession),
            ("Project model evicts the oldest snapshot, not a reused slot", ProjectModelTests.OldestSnapshotIsEvicted),
            ("Project model rejects malformed ancestry and budgets", ProjectModelTests.InvalidAncestryAndBudgets),
            ("Project model bounds cyclic graphs and separates metadata/content", ProjectModelTests.GraphsAndSeparateFreshness),
            ("Project model bounds complete serialized graphs and unresolved evidence", ProjectModelTests.GraphSerializedByteLimit),
            ("Project model provider integration preserves exact evidence", ProjectModelTests.ProviderContractIntegration),
            ("Project model typed preview preserves exact native source and partial bounds", ProjectModelTypedPreviewTests.AdaptationAndBounds),
            ("Project model measures 1k/10k/50k cached performance", ProjectModelTests.CachedPerformance),
            ("Feature catalog preserves target/evidence separation and bounded pagination", FeatureCatalogPagination),
            ("Paging totals: pageCount is ceil(totalItems / count), 0 when empty, null when the total is unknown", PageTotalsArithmetic),
            ("Feature catalog rejects invented evidence and unimplemented support claims", FeatureCatalogValidation),
            ("Target capabilities separate API, implementation and qualification", CapabilityRulesTests.AvailabilitySeparatesEvidence),
            ("Target capabilities preserve native blockers and unavailable services", CapabilityRulesTests.AvailabilityPreservesTargetBlockers),
            ("Target capabilities reject unknown status values", CapabilityRulesTests.AvailabilityRejectsUnknownStates),
            ("Safety capability blockers preserve native import eligibility", CapabilityRulesTests.SafetyImportEligibilityPreservesNativeBoundary),
            ("Object identities distinguish exact paths and scoped names", ObjectIdentityTests.ExactPathsAndScopedNames),
            ("Object identities resolve canonical scope boundaries", ObjectIdentityTests.CanonicalPathScopes),
            ("Relative block and group paths resolve below the selected PLC or scope", ObjectIdentityTests.RelativePathsBecomeAbsolute),
            ("Duplicate native names require exact scope or path", ObjectIdentityTests.DuplicateNamesRequireScope),
            ("Mutations reject mixed or contradictory software scopes", ObjectIdentityTests.MutationScopeSelection),
            ("Generated native groups cannot be confused with user folder names", ObjectIdentityTests.GeneratedGroupBoundary),
            ("Case-only namespace aliases cannot create unpreviewed targets", ObjectIdentityTests.NamespaceCaseAliasesCannotCreateTargets),
            ("Namespaced sources preserve exact declaration scope", NamespaceSourceTests.NamespaceSourcesPreserveExactScope),
            ("Namespace envelopes cannot hide imported object scope", NamespaceSourceTests.NamespaceEnvelopeCannotHideObjectScope),
            ("Malformed namespace and qualified declarations are rejected", NamespaceSourceTests.NamespaceMalformedAndQualifiedDeclarationsRejected),
            ("Namespace words in source comments and literals remain content", NamespaceSourceTests.NamespaceKeywordsInCommentsAndLiteralsRemainContent),
            ("Artifact transfer is bounded and hashes the complete immutable read", ArtifactTransfer),
            ("Artifact continuation chunks reuse the sequence digest until length or write time changes", ArtifactDigestReuse),
            ("Content publication sweeps stale temporary files and removes its own after a failed publish", StoreRetentionTests.PublishContentLeavesNoTemporaryFiles),
            ("Record retention evicts by rank then age and refuses when every record is kept", StoreRetentionTests.RecordRetentionEvictsByRankThenAge),
            ("Export retention prunes only old or oversized block export files", StoreRetentionTests.ExportRetentionPrunesOnlyOldBlockExports),
            ("Artifact path check resolves without opening or hashing the file", StoreRetentionTests.ArtifactResolveCheckedDoesNotOpenTheFile),
            ("AutomationML store evicts the oldest unreferenced record at its cap", StoreRetentionTests.AutomationMlStoreEvictsAtTheRecordCap),
            ("AutomationML chunked reads verify the record once and still catch a replaced file", StoreRetentionTests.AutomationMlChunkedReadsVerifyOnceAndStillCatchChanges),
            ("AutomationML report pages reuse the parsed report and refuse a replaced one", StoreRetentionTests.AutomationMlReportPagesReuseTheParsedReport),
            ("Artifact transfer rejects traversal, siblings and invalid ranges", ArtifactBoundaries),
            ("Artifact journal replacement preserves complete reads and truthful missing-path errors", ArtifactJournalReplacement),
            ("Journal replacement retries unchanged-name, sharing and lock failures within a finite bound", JournalReplacementRetry),
            ("Framing preserves UTF-8 across individual-byte reads", FramingUnicode),
            ("Framing preserves unread LF and CRLF frames", FramingMultiple),
            ("Framing spans the internal 8 KiB buffer", FramingLarge),
            ("Framing rejects EOF with an incomplete frame", FramingTruncated),
            ("Framing rejects EOF between frames", FramingEnd),
            ("Framing enforces the exact byte limit", FramingLimit),
            ("Framing rejects invalid UTF-8", FramingInvalidUnicode),
            ("Framing observes cancellation", FramingCancellation),
            ("Request envelope round-trips arguments and defaults", RequestEnvelope),
            ("Request size is capped before transport", RequestLimit),
            ("A request the workers cannot load is refused before transport", RequestWorkerReadable),
            ("A worker recovers the request id of a frame it cannot load", WorkerLoopTests.UnloadableRequestKeepsItsId),
            ("Response result survives JSON document disposal", ResponseResult),
            ("Response rejects mismatched IDs and versions", ResponseMismatch),
            ("Response rejects malformed envelopes", ResponseMalformed),
            ("Response preserves worker error code and details", ResponseError),
            ("Bridge serializes overlapping callers and pairs responses", BridgeConcurrentCalls),
            ("Bridge remains usable after an operation error", BridgeOperationError),
            ("Bridge rejects invalid requests without faulting", BridgeInvalidRequest),
            ("Bridge timeout keeps the request in flight and never replays", BridgeTimeout),
            ("Bridge active cancellation keeps the request in flight and never replays", BridgeActiveCancellation),
            ("Bridge records a late response after cancellation and continues", BridgeLateCompletion),
            ("Bridge held cleanup that times out keeps the bridge usable", BridgeHeldCleanupTimeout),
            ("Bridge cancellation while queued leaves session usable", BridgeQueuedCancellation),
            ("Bridge queued call gives up after the bridge timeout without sending", BridgeQueueTimeout),
            ("Bridge queue wait is separate from the operation timeout", BridgeSeparateQueueTimeout),
            ("The engineering dispatcher gives up queued calls after the queue timeout without sending", DispatcherQueueTimeout),
            ("Bridge long operations get their own timeout", BridgeLongOperationTimeout),
            ("Bridge admitted dispatch gets the deadline of the operation its lease admitted", BridgeAdmittedDispatchDeadline),
            ("Bridge pre-cancelled call never starts a worker", BridgePreCancelled),
            ("Bridge mismatched response ID is recoverable", () => BridgeTerminalFault("wrongId", "ProtocolMismatch")),
            ("Bridge mismatched protocol version is recoverable", () => BridgeTerminalFault("wrongVersion", "ProtocolMismatch")),
            ("Bridge malformed response is recoverable", () => BridgeTerminalFault("malformed", "InvalidResponse")),
            ("Bridge disconnect is recoverable", () => BridgeTerminalFault("disconnect", "WorkerDisconnected")),
            ("Bridge truncated response is recoverable", () => BridgeTerminalFault("truncated", "WorkerDisconnected")),
            ("Bridge reports worker exit before connection", BridgeEarlyExit),
            ("Bridge rejects a same-user impostor before sending any request", BridgeImpostor),
            ("Bridge rechecks the launched worker before another request", BridgePeerExit),
            ("Bridge owner observations never launch a worker and preserve explicit startup", BridgeOwnerObservation),
            ("Bridge owner observations preserve disabled cancelled disposed and exited-worker states", BridgeOwnerRefusals),
            ("Bridge connect timeout and cancellation before sending leave the bridge usable", BridgeConnectTimeout),
            ("Bridge reports missing executable", BridgeMissingWorker),
            ("Disabled native bridge refuses existing executables without becoming faulted", BridgeDisabled),
            ("Bridge disposal rejects further calls", BridgeDisposed),
            ("Bridge shutdown observes clean worker exit and unused workers", BridgeShutdownSuccess),
            ("Bridge shutdown retains a nonzero exit after a successful response", BridgeShutdownFailure),
            ("Native API lifetime spans operations and shuts down once at worker disposal", NativeRuntimeLifetimeTests.DefersShutdownUntilWorkerDisposal),
            ("Native API shutdown failures propagate and are never retried", NativeRuntimeLifetimeTests.DoesNotRetryShutdownFailures),
            ("Unused workers do not initialize or shut down optional native runtimes", NativeRuntimeLifetimeTests.UnusedWorkerHasNoNativeShutdown),
            ("host_build_identity reports the source commit a bundle manifest records", BuildIdentityTests.BundleReportsItsSourceCommit),
            ("Clean worker EOF ignores only redundant closed-pipe flush", WorkerPipeWriterTests.ClosedPeer),
            ("Worker write and unrelated disposal failures remain visible", WorkerPipeWriterTests.FailuresRemainVisible),
            ("IL safety guard accepts descriptor-only inspection", WorkerSafetyGuard.TestsAcceptSafe),
            ("IL safety guard rejects explicit, using, nested disposal and descriptor escape", WorkerSafetyGuard.TestsRejectUnsafe),
            ("IL guard accepts cross-reference walks that read native text properties only", WorkerSafetyGuard.CrossReferenceGuardAcceptsTextReads),
            ("IL guard rejects cross-reference object-link reads outside the listed readers, lambdas included", WorkerSafetyGuard.CrossReferenceGuardRejectsObjectReads),
            ("IL guard accepts drive RAM-to-ROM from its one reviewed caller, lambdas included", WorkerSafetyGuard.DriveGuardAcceptsReviewedCallers),
            ("IL guard rejects drive factory reset, online security reads and unreviewed RAM-to-ROM or upload callers", WorkerSafetyGuard.DriveGuardRejectsUnreviewedCalls),
            ("Offline analysis respects native call access and reference direction", OfflineEvidenceTests.NativeCallsAndDirection),
            ("Offline analysis separates reads, writes and unknown access", OfflineEvidenceTests.NativeReadWriteClassification),
            ("I/O address analysis preserves bit/byte widths and rejects unsupported areas", OfflineEvidenceTests.NativeIoAddressWidths),
            ("I/O conflicts preserve range boundaries and unknown ownership", OfflineEvidenceTests.IoConflictsRespectBoundsAndUnknownOwners),
            ("Instance targets respect canonical software scope boundaries", OfflineEvidenceTests.InstanceTargetsRespectCanonicalScopes),
            ("Incomplete indexes cannot prove unique instance targets", OfflineEvidenceTests.InstanceTargetsRejectIncompleteNameUniqueness),
            ("Instance resolution never guesses a namespace", OfflineEvidenceTests.InstanceTargetsNeverGuessNamespaces),
            ("Instance targets use exact native type relations", OfflineEvidenceTests.InstanceTargetsUseExactNativeTypeRelations),
            ("Native member identities preserve owner and component boundaries", OfflineEvidenceTests.NativeMemberKeysPreserveOwnerAndComponentBoundaries),
            ("Native interface normalization preserves sparse array values and nested UDT members", OfflineEvidenceTests.InterfaceSparseArraysAndNestedTypes),
            ("Native instance declarations preserve member ownership and sections", OfflineEvidenceTests.InterfaceInstanceDeclarationsAndSectionOwnership),
            ("Unsupported array paths and bounds remain explicit", OfflineEvidenceTests.InterfaceArrayPathsStayExplicitWhenUnresolved),
            ("Interface normalization obeys traversal bounds without expanding arrays", OfflineEvidenceTests.InterfaceNormalizationIsBounded),
            ("Native symbolic matching preserves nested and instance boundaries", OfflineEvidenceTests.NativeSymbolsKeepNestedAndInstanceBoundaries),
            ("Worker translation admission ledgers stay provisional until the default-mode packet", TranslationAdmissionLedgerTests.ProvisionalAndFinalRestrictedLedgers),
            ("Deletion policies and empty group checks fail closed", DependencyRulesTests.DeletionPolicyAndEmptyGroupsFailClosed),
            ("Dependency token scans preserve unresolved evidence", DependencyRulesTests.NativeDependencyTokensAreConservative),
            ("Dependency scans read block exports above 4 Mi characters", DependencyRulesTests.LargeExportsReachTheDependencyScan),
            ("Dependency exclusion preserves same-name declarations in other owners", DependencyRulesTests.SelectedDeclarationExclusionPreservesOtherOwners),
            ("Graphical patches preserve untouched native content", EngineeringSourcesTests.GraphicalPatchesPreserveUntouchedNativeContent),
            ("Typed exact owners never fall back to names", TypedGraphicalResolutionTests.ExactOwnersNeverFallBackToNames),
            ("Typed tag and DB symbol bindings reject new ambiguity", TypedGraphicalResolutionTests.SymbolBindingsRejectNewAmbiguity),
            ("Typed UDT identities require exact namespace and scope", TypedGraphicalResolutionTests.TypesRequireExactNamespaceAndScope),
            ("Typed nested UDT resolution follows the declaring namespace", TypedGraphicalResolutionTests.NestedUdtUsesDeclaringNamespaceEvenWithInlineMembers),
            ("Typed member paths reject ambiguity and unsupported arrays", TypedGraphicalResolutionTests.MemberPathsRejectAmbiguityArraysAndLiteralBoundaryConfusion),
            ("Typed resolution preserves complete retained native declarations", TypedGraphicalResolutionTests.RetainedNativeDeclarationsRemainCompletelyUnchanged),
            ("Typed raw payload rejects unknown fields, nulls and JSON coercions", TypedGraphicalTests.RawPayloadRejectsUnknownNullAndCoercedValues),
            ("Typed payload identities reject line breaks without trimming or rewriting", TypedGraphicalTextBoundaryTests.CompleteIdentityTextIsRequired),
            ("Typed reader retains opaque native content and reports incomplete coverage", TypedGraphicalTests.ReaderRetainsOpaqueContentAndReportsCoverage),
            ("Typed template cultures follow the target project without discarding text", TypedGraphicalTests.TemplateCulturesFollowTheTargetProject),
            ("Typed network insertion preserves prior XML with deterministic collision-free IDs", TypedGraphicalTests.InsertPreservesEntirePriorDocumentAndAllocatesDeterministically),
            ("Typed versions, languages and invalid topology fail closed", TypedGraphicalTests.VersionsLanguagesAndTopologyFailClosed),
            ("Typed operand resolution never guesses types or writable outputs", TypedGraphicalTests.TypesWritesAndUnresolvedOperandsNeverGuess),
            ("Typed replacement refuses opaque network boundaries", TypedGraphicalTests.OpaqueNetworksCannotBeReplacedAsCompleteGraphs),
            ("Typed advanced profiles require exact target and provenance", TypedGraphicalTests.AdvancedProfilesCannotBeEnabledByNameOrWrongTarget),
            ("Typed comparisons retain independently specified pins and overload", TypedGraphicalTests.ComparisonUsesIndependentPinAndOverloadExpectations),
            ("Typed constants enforce numeric and time bounds without implicit conversions", TypedGraphicalTests.ConstantsRespectExactSignedUnsignedAndTimeBounds),
            ("Typed calls bind exact interfaces and reject wrong parameter direction", TypedGraphicalTests.CallsBindExactInterfacesAndRejectInvalidDirections),
            ("Typed cross-unit calls require a relation, publication and their own profile", TypedGraphicalTests.CrossUnitCallsRequireRelationPublicationAndTheirOwnProfile),
            ("Typed FB calls require exact instance ownership and explicit sharing", TypedGraphicalTests.FbInstancesRequireExactOwnershipAndIntentionalSharing),
            ("Typed bounded edits preserve IDs and reject shared opaque access", TypedGraphicalTests.BoundedEditsPreserveIdsAndRejectSharedUnknownAccess),
            ("Typed IDs and separately qualified target routes fail closed", TypedGraphicalTests.OpaqueDuplicateIdsAndUnsupportedRoutesFailClosed),
            ("Typed creation retains complete native defaults and rejects missing declaration prototypes", TypedGraphicalTests.CreationRetainsCompleteNativeDefaultsAndRejectsMissingPrototypes),
            ("Typed branch fanout and stateful profile storage retain explicit semantics", TypedGraphicalTests.BranchFanoutAndStatefulStorageFollowIndependentExpectations),
            ("Typed raw payload accepts only exact MOVE, arithmetic, edge and TONR families", TypedGraphicalTests.RawPayloadAcceptsOnlyExactNewFamilies),
            ("Typed DInt and Real comparisons use exact overloads without conversion", TypedGraphicalTests.NumericComparisonsUseExactDIntAndRealOverloads),
            ("Typed MOVE and arithmetic keep one exact operand type", TypedGraphicalTests.MoveAndArithmeticKeepOneExactType),
            ("Typed TONR and edge detectors require exact IEC storage", TypedGraphicalTests.TonrAndEdgeDetectorsRequireExactIecStorage),
            ("Typed reader covers the independently captured native instruction corpus", TypedGraphicalCorpusTests.ReadCapturedNetworks),
            ("Typed emitter preserves every independently captured native instruction profile", TypedGraphicalCorpusTests.EmitCapturedInstructionProfiles),
            ("Typed replacement retains known native instruction and wire IDs", TypedGraphicalCorpusTests.ReplacementRetainsKnownNativeIds),
            ("Typed SUB/DIV read and replace TIA's Card-less import form", TypedGraphicalCorpusTests.NonExpandableMathReadsWithoutExportedCard),
            ("Typed global FB instances retain native storage defaults without guessing layouts", TypedGraphicalTests.GlobalInstanceTemplatesRetainObservedDefaults),
            ("Typed structured members map only onto an identical captured member", TypedGraphicalTests.StructuredMembersMapOnlyOntoIdenticalCapturedMembers),
            ("Typed qualification-only templates serve only the component qualification scratch", TypedGraphicalTests.QualificationOnlyTemplatesServeOnlyTheComponentScratch),
            ("Typed component multi-instances map onto the captured dependent DB member only", TypedGraphicalTests.ComponentDependentDbFollowsItsCapturedEffect),
            ("Typed factories preserve every captured scalar creation and instance default", TypedGraphicalTests.CapturedCreationAndInstanceDefaultsRemainComplete),
            ("Typed captured branches preserve the complete native XML after replacement", TypedGraphicalCorpusTests.CapturedBranchRoundtripPreservesCompleteNativeXml),
            ("Typed inserted networks allocate native UIds within their own network", TypedGraphicalCorpusTests.NewNetworkIdsAreNativeScoped),
            ("Typed FBD structural replacement matches independently observed native ordering", TypedGraphicalCorpusTests.StructuralFbdReplacementMatchesObservedNativeOrder),
            ("Typed multi-instance mapping preserves observed embedded defaults and direct DB starts", TypedGraphicalTests.MultiInstanceTemplatesPreserveObservedShapes),
            ("Typed dependent-instance effect manifest is selected by route", TypedGraphicalTests.DependentEffectManifestFollowsRoute),
            ("Typed IEC dependent effect appends only the captured member", TypedGraphicalTests.IecDependentEffectAppendsOnlyTheCapturedMember),
            ("Typed transitive effect reproduces the captured parents", TypedGraphicalTests.TransitiveEffectReproducesTheCapturedParents),
            ("Typed first network goes before the block title of a network-free caller", TypedGraphicalTests.FirstNetworkGoesBeforeTheBlockTitle),
            ("Graphical patch failures are atomic", EngineeringSourcesTests.GraphicalPatchFailuresAreAtomic),
            ("Native readback detects collateral XML loss", EngineeringSourcesTests.NativeReadbackDetectsCollateralLoss),
            ("Protected native generated blocks do not request unavailable checksums", EngineeringFingerprintTests.ProtectedNativeGeneratedBlocksDoNotRequestChecksums),
            ("User checksum failures cannot become generated exclusions", EngineeringFingerprintTests.UserFingerprintFailuresCannotBecomeGeneratedExclusions),
            ("Native fingerprint values and missing providers remain distinct", EngineeringFingerprintTests.NativeFingerprintValuesAndMissingProvidersStayDistinct),
            ("Protected in-work test instances use native fingerprints only", EngineeringFingerprintTests.ProtectedInWorkTestInstancesUseNativeFingerprintsOnly),
            ("Library changes refuse inherited inconsistent PLC data types", EngineeringFingerprintTests.LibraryChangesRefuseInheritedInconsistentTypes),
            ("Kept fingerprint content needs the same saved project state", EngineeringFingerprintTests.KeptProjectContentNeedsTheSameSavedState),
            ("Fingerprint content read during a change is not kept", EngineeringFingerprintTests.ProjectContentReadDuringAChangeIsNotKept),
            ("Only prepared-change steps keep fingerprint content", EngineeringFingerprintTests.OnlyPreparedChangeStepsKeepProjectContent),
            ("Kept fingerprint content serves other targets without inconsistent blocks", EngineeringFingerprintTests.KeptProjectContentServesOtherTargetsWithoutInconsistentBlocks),
            ("A source batch skips its preflight only in the saved state of preparation", EngineeringFingerprintTests.BatchPreflightIsSkippedOnlyInTheSavedStateOfPreparation),
            ("Pure reads keep fingerprint content with reuse on", EngineeringFingerprintTests.PureReadsKeepProjectContentWithReuseOn),
            ("The incremental after-fingerprint takes only unchanged bystanders", EngineeringFingerprintTests.IncrementalAfterFingerprintTakesOnlyUnchangedBystanders),
            ("A PLC baseline compile reuses only the clean compile of the unchanged project", EngineeringFingerprintTests.PlcBaselineReusesOnlyTheCleanCompileOfTheUnchangedProject),
            ("Unsaved edits are judged on the save state this session left", UnsavedEditTests.UnsavedEditsAreJudgedOnTheSaveStateThisSessionLeft),
            ("Unsaved-edit assessments name their signal and moment", UnsavedEditTests.UnsavedEditAssessmentNamesItsSignalAndMoment),
            ("Change summaries keep the unsaved-edit verdict", UnsavedEditTests.ChangeSummaryKeepsTheUnsavedEditVerdict),
            ("Later changes reuse the session archive only from the state the chain saved", SessionArchiveTests.LaterChangesReuseTheSessionArchiveOnlyFromTheStateTheChainSaved),
            ("The session archive is hashed only when the chain holds", SessionArchiveTests.TheSessionArchiveIsHashedOnlyWhenTheChainHolds),
            ("A reused session archive counts as the recovery-archive milestone", SessionArchiveTests.AReusedSessionArchiveCountsAsTheRecoveryArchiveMilestone),
            ("HMI changes reuse the session archive only for the scope the chain first captured", SessionArchiveTests.HmiChangesReuseTheArchiveOnlyForTheScopeTheChainFirstCaptured),
            ("Tag imports verify supplied values and preserve untouched members", TagTableImportTests.ReadbackAndPreservation),
            ("Tag import fingerprints ignore serialization but retain declaration changes", TagTableImportTests.ContentFingerprint),
            ("Tag import compilation tolerates only existing complete diagnostics", TagTableImportTests.CompileDelta),
            ("Compile baselines classify existing, resolved and introduced findings", TagTableImportTests.CompileBaselineClassification),
            ("Compile baselines list warnings outside the change's own objects as revealed", TagTableImportTests.WarningsOutsideTheChangesOwnObjectsAreRevealed),
            ("Intent log write failures never fail an applied change", TagTableImportTests.IntentLogWriteFailuresNeverFailAnAppliedChange),
            ("Source refresh separates number, interface and body, ignoring serialization IDs", TagTableImportTests.SourceRefreshParts),
            ("Temporary external sources are named per change and per batch item", TemporarySourceTests.NamesCarryTheBatchIndex),
            ("A temporary external source is removed after generation and the user's own sources stay", TemporarySourceTests.SuccessRemovesTheSourceAfterGeneration),
            ("Batch items remove their own temporary sources and the parent reports each with its index", TemporarySourceTests.BatchItemsRemoveTheirOwnSources),
            ("A failed generation still removes its temporary source and surfaces its own exception", TemporarySourceTests.FailingGenerationStillRemovesTheSource),
            ("A temporary source that cannot be removed is named in the change result, never thrown", TemporarySourceTests.FailedRemovalIsRecordedNotThrown),
            ("Unresolved symbols are listed from compiler messages without guessing", TagTableImportTests.UnresolvedSymbols),
            ("Library locate merges names and compiler symbols case-insensitively", LibraryLocateTests.RequestsMergeNamesAndCompilerSymbols),
            ("Library locate refuses invalid names", LibraryLocateTests.RequestsRefuseInvalidNames),
            ("Library locate recommends a committed default version from a global library", LibraryLocateTests.GlobalTypeRecommendsCommittedDefault),
            ("Library locate falls back to released versions and refuses unusable types", LibraryLocateTests.VersionSelectionFallsBackToReleasedVersions),
            ("Library locate prefers an exact spelling over a case-only match", LibraryLocateTests.CaseHandlingPrefersExactSpelling),
            ("Library locate reports the same name in several libraries as ambiguous", LibraryLocateTests.SameNameInSeveralLibrariesIsAmbiguous),
            ("Library locate prefers the PLC and the project library", LibraryLocateTests.ProjectLibraryAndPlcTakePrecedence),
            ("Library locate matches type families to the compiler kind", LibraryLocateTests.TypeFamiliesFollowTheCompilerKind),
            ("Library locate finds master copies by content name", LibraryLocateTests.MasterCopiesMatchOnContentNames),
            ("Library locate reports an incomplete search as unknown", LibraryLocateTests.IncompleteSearchIsUnknownNotMissing),
            ("Library locate hints closed libraries by name prefix only", LibraryLocateTests.ClosedLibraryHintsAreNamePrefixesOnly),
            ("PLC reference scan skips comments, strings, free text and locals and keeps indices", PlcTagReferenceTests.Scanner),
            ("PLC reference paths parse and format without indices", PlcTagReferenceTests.Paths),
            ("PLC symbol model resolves DB, type, tag and opaque members", PlcTagReferenceTests.Model_),
            ("PLC reference report groups unresolved paths with candidates", PlcTagReferenceTests.Report),
            ("PLC reference rename rewrites only reviewed broken paths in code", PlcTagReferenceTests.Rename),
            ("Confirmed intent is recorded, compared and never evaluated", TagTableImportTests.ConfirmedIntent),
            ("Change milestones say whether the project edit is complete", TagTableImportTests.ChangeMilestones),
            ("Block import readback differences get their own milestone status in every summary", TagTableImportTests.BlockImportReadbackMilestones),
            ("Resolved change outcomes replay and unresolved ones block preparation", TagTableImportTests.ChangeLifecycleRules),
            ("Change restore refuses each pre-check before any native call", TagTableImportTests.RestorePreChecks),
            ("Intent decision log skips a half-written line", TagTableImportTests.DecisionLogSkipsTornLines),
            ("Worker errors map only the exact Siemens security and license types", WorkerLoopTests.ErrorCodesMatchExactSiemensTypes),
            ("Worker request lines refuse a partial frame at EOF", WorkerLoopTests.BoundedLineRefusesPartialFrames),
            ("Unescaped XML and non-ASCII request text crosses the UTF-8 pipe exactly, one frame per line", WorkerLoopTests.UnescapedRequestTextCrossesThePipe),
            ("Exact block paths yield their group chain for a direct lookup", BlockPathChainTests.GroupChainIsReadFromExactBlockPaths),
            ("Worker answers an oversize write with a summary and refuses an oversize read", WorkerLoopTests.OversizeWriteIsSummarizedAndOversizeReadIsRefused),
            ("Worker skips the full collect only for a short run of status calls", WorkerLoopTests.LightOperationsCollectOnlyEveryTenth),
            ("UMAC role changes plan exact effects and preserve administrators", UmacRoleRulesTests.PlansExactEffectsAndPreservesAdministrators),
            ("Graphical fragments use the native default namespace", EngineeringSourcesTests.GraphicalFragmentsUseNativeDefaultNamespace),
            ("Imported block readback ignores provenance and empty texts", EngineeringSourcesTests.ImportedBlockReadbackIgnoresProvenanceAndEmptyTexts),
            ("Imported block readback ignores the comments TIA drops from Informative OB members", EngineeringSourcesTests.ImportedBlockReadbackIgnoresInformativeMemberComments),
            ("Native FlgNet exports pass the import structure check", NetworkStructureTests.NativeExportsPassTheStructureCheck),
            ("A wire to a nested or missing Access is refused at prepare", NetworkStructureTests.NestedAccessWireIsRefusedAtPrepare),
            ("Imported block readback ignores UId renumbering", NetworkStructureTests.ContentReadbackIgnoresUidRenumbering),
            ("Native network insertion preserves existing units and checks IDs", EngineeringSourcesTests.NativeNetworkInsertionPreservesExistingUnitsAndChecksIds),
            ("Native calls preserve instances and expose unresolved arguments", EngineeringSourcesTests.NativeCallsPreserveInstancesAndExposeUnresolvedArguments),
            ("Graphical call rewiring does not mutate shared accesses", EngineeringSourcesTests.GraphicalCallRewiringDoesNotMutateSharedAccesses),
            ("Source preview includes every same-line declaration", EngineeringSourcesTests.AllDeclarationsArePreviewed),
            ("Source lexer ignores declarations inside comments and literals", EngineeringSourcesTests.CommentsAndLiteralsDoNotCreateDeclarations),
            ("Source preview rejects unbalanced and out-of-scope declarations", EngineeringSourcesTests.ScopeAndBalanceAreEnforced),
            ("Source lexer reads REGION titles and #identifiers as text, not keywords", EngineeringSourcesTests.RegionTitlesAndLocalIdentifiersAreNotKeywords),
            ("SIMATIC SD scan reads native export headers as pragmas and reports a pinned block number", EngineeringSourcesTests.NativeSimaticSdHeadersAreScannedAsPragmas),
            ("SCL pre-flight refuses unquoted reserved declared names with line, word and quoted fix", SclReservedIdentifiersTests.UnquotedReservedNamesAreRefused),
            ("SCL pre-flight passes quoted names, comments, strings and references", SclReservedIdentifiersTests.QuotedCommentedAndReferencedNamesPass),
            ("SCL pre-flight reads titles and header values as text", SclReservedIdentifiersTests.TitlesAndHeaderValuesPass),
            ("SCL pre-flight decides the native probe matrix as TIA V21 did", SclReservedIdentifiersTests.MatrixPositionsMatchTia),
            ("SCL pre-flight decides every swept word as TIA V21 did", SclReservedIdentifiersTests.SweepResultsAreMatched),
            ("SCL pre-flight lists several names and caps the list", SclReservedIdentifiersTests.SeveralNamesAreListedAndCapped),
            ("SCL pre-flight accepts every SCL source the repository carries", SclReservedIdentifiersTests.RepositorySourcesPass),
            ("Block XML preparation names a part listed before its feeder", GraphicalFlowOrderTests.PartListedBeforeItsFeederIsNamed),
            ("Block XML power-flow hint stays silent on every native export", GraphicalFlowOrderTests.RepositoryExportsPass),
            ("A refused block import whose targets are unchanged reads as not changed", TemporarySourceTests.RefusedImportReadsAsNotChanged),
            ("change_restore rechecks a refused import first, in any instance", TemporarySourceTests.RefusedImportRestoreRoutes),
            ("A refused block import batch is rolled back in place only when every written item can be restored", TemporarySourceTests.RefusedBatchImportRollbackPlans),
            ("Native XML import envelope rejects hidden objects, duplicate IDs and DTDs", EngineeringSourcesTests.XmlEnvelopeRejectsHiddenObjectsAndDuplicateIds),
            ("Recovery preflight enforces TIA project-directory boundary without creating files", EngineeringPathsTests.LengthBoundaryIsPure),
            ("Recovery preflight rejects invalid project components and relative roots", EngineeringPathsTests.InvalidPathsRejected),
            ("Archive staging preflight enforces the native 143-character boundary", EngineeringPathsTests.ArchiveStagingBoundaryIsPure),
            ("Library upgrade preflight measures the longer retrieved directory", EngineeringPathsTests.LibraryUpgradeTargetIsTheLongerDirectory),
            ("Archive staging preflight rejects invalid paths", EngineeringPathsTests.ArchivePathsRejectInvalidComponents),
            ("Recovery archives retain unique short names within the native path limit", EngineeringPathsTests.RecoveryArchiveUsesShortName),
            ("Project upgrade accepts V14-V20 projects and archives and refuses V13 and older and V21 and newer before any read", ProjectUpgradeRulesTests.VersionsAndRefusals),
            ("Project upgrade copies stay inside the owned destination, outside the source folder and within the native path limit", ProjectUpgradeRulesTests.LayoutStaysOwnedAndBounded),
            ("Project upgrade summarizes the conversion log's project success marker and message counts", ProjectUpgradeRulesTests.ConversionLogSummary),
            ("Project upgrade reads the real version and project name from the project marker, not the file name", ProjectUpgradeRulesTests.MarkerDeclaresTheRealVersion),
            ("Project upgrade refuses a project folder holding another project or archive", ProjectUpgradeRulesTests.FolderHoldsOneProject),
            ("Project upgrade evidence collection records its own failure and never replaces TIA's outcome", ProjectUpgradeRulesTests.EvidenceNeverReplacesTheOutcome),
            ("Project upgrade reconciliation trusts only a completed receipt of the admitted source at the observed layout", ProjectUpgradeRulesTests.ReceiptProvesOnlyACompletedUpgradeAtTheLayout),
            ("Change archive retention deletes only archives of applied changes older than the retention, with a receipt", ChangeArchiveRetentionTests.PrunesOnlyOldAppliedArchives),
            ("Change archive retention refuses an out-of-range period and ignores a missing directory", ChangeArchiveRetentionTests.RefusesOutOfRangeRetentionAndMissingDirectory),
            ("Change input sourceRef inlines an artifact-directory file and records its SHA-256", ChangeInputAndCompactionTests.SourceRefInlinesArtifactFileWithHash),
            ("Change input sourceRef inlines every source_upsert batch item", ChangeInputAndCompactionTests.SourceRefInlinesEveryBatchItem),
            ("A source_upsert patch keeps its unified diff in change summaries", ChangeInputAndCompactionTests.SourcePatchDiffStaysInSummaries),
            ("Change input xmlRef inlines a committed upload", ChangeInputAndCompactionTests.XmlRefInlinesCommittedUpload),
            ("Change input xmlRef inlines a Classic HMI export for hmi_classic_import and hmi_classic_screen_edit", ChangeInputAndCompactionTests.ClassicHmiXmlRefInlinesTheExportDocument),
            ("xmlRef takes the hash-checked {path, sha256, bytes?} shape, also in additionalScreens members", ChangeInputAndCompactionTests.XmlRefObjectFormIsHashCheckedEverywhere),
            ("Change input references stay inside the artifact directory, bounded, UTF-8 and exclusive of inline text", ChangeInputAndCompactionTests.InputReferencesAreBoundedAndExclusive),
            ("Change results are summarized with compile counts, introduced findings and artifact paths", ChangeInputAndCompactionTests.ChangeViewsAreSummarized),
            ("Change status journals are summarized", ChangeInputAndCompactionTests.ChangeStatusJournalsAreSummarized),
            ("HMI compile summaries carry a cut listing's total, a cached answer and a bounded finding delta by owner", ChangeInputAndCompactionTests.HmiCompileSummariesCarryTotalsCacheFlagsAndFindingDelta),
            ("Compile summaries at every detail level say the warnings are incomplete (G-012)", ChangeInputAndCompactionTests.CompileSummariesSayWarningsAreIncomplete),
            ("Classic screen receipts become decision summaries with the target identity once", ClassicScreenSummaryTests.ClassicScreenReceiptsBecomeDecisionSummaries),
            ("Classic screen summaries cover prepare, failure and the journal read from disk", ClassicScreenSummaryTests.ClassicScreenSummariesCoverPrepareFailureAndJournal),
            ("Classic screen captures are summarized without their artifact maps", ClassicScreenSummaryTests.ClassicScreenCapturesAreSummarized),
            ("A tag_set batch summary lists every item", ChangeInputAndCompactionTests.TagBatchSummariesListEveryItem),
            ("detail=standard reduces HMI artifact maps; summaries carry stage timings", ChangeInputAndCompactionTests.DetailLevelsReduceHmiArtifactMaps),
            ("Classic screen batches above the bridge request are refused with an ordered split that fits", ChangeInputAndCompactionTests.ScreenBatchesAreSizedAgainstTheBridgeRequest),
            ("A project's lock owners are the other Portals that have it open", ProjectLockRulesTests.HoldersAreOtherPortalsWithTheSameProject),
            ("Other Openness clients exclude this worker; only clients in a call are busy", OpennessClientRulesTests.OtherClientsAndBusyClients),
            ("A busy-Portal refusal names the client, marks exited ones and never disconnects", OpennessClientRulesTests.BusyRefusalNamesTheClientAndNeverEvicts),
            ("waitForIdleSeconds is absent or an integer from 0 to 60", OpennessClientRulesTests.WaitSecondsAreBounded),
            ("Only old preparations no worker holds are pruned", StaleChangeDirectoriesTests.OnlyOldUnheldPreparationsArePruned),
            ("Graphical text renders LAD/FBD logic as Boolean statements", GraphicalNetworkTextTests.LadderLogicBecomesBooleanStatements),
            ("Graphical text renders F-FBD Safety instructions by name, instance and pins", SafetyReviewTests.SafetyInstructionsRenderByNameAndPins),
            ("Safety change review matches networks by content, not by renumbered ID", SafetyReviewTests.ReviewMatchesNetworksByContent),
            ("Safety change review shows signatures before and after and requires acceptance", SafetyReviewTests.ReviewShowsSignaturesAndAcceptance),
            ("Worker guard admits only reads, login, logoff, printout and F-I/O status block generation of the safety program", SafetyReviewTests.WorkerGuardAllowsOnlyReviewedSafetyCalls),
            ("Safety program review reads operands with their access, instructions with their pins and coil assignments", SafetyProgramReviewTests.OperandsInstructionsAndAssignmentsAreRead),
            ("Safety program review classifies acknowledgment sources and finds unreported diagnostic outputs", SafetyProgramReviewTests.AcknowledgmentsAndDiagnosticOutputsAreClassified),
            ("Safety program review finds standard I/O, PROFIsafe frames, unread and unused objects and drive telegram operands", SafetyProgramReviewTests.ReviewFindsStandardIoFramesAndUnusedObjects),
            ("Safety program review groups failsafe channel parameters per channel", SafetyProgramReviewTests.ChannelParametersGroupPerChannel),
            ("Safety program review shows 1oo2 pairs, deactivated and unused active F-channels and duplicate PROFIsafe addresses", SafetyProgramReviewTests.ChannelViewPairsAndUnusedActiveChannels),
            ("Safety program review flags structured tag members, unresolved globals and acknowledgments from unverified I/O", SafetyProgramReviewTests.StructuredTagsUnresolvedGlobalsAndUnverifiedAcknowledgments),
            ("Graphical text renders boxes and calls with pin bindings", GraphicalNetworkTextTests.BoxesAndCallsShowPinBindings),
            ("Graphical text renders SCL networks as source text", GraphicalNetworkTextTests.StructuredTextBecomesSclSource),
            ("Typed graphical exports render as text or are refused under seeded mutations", GraphicalNetworkTextRobustnessTests.SeededMutationsAreRenderedOrRefused),
            ("The worker's export reader refuses nesting beyond its depth bound", GraphicalNetworkTextRobustnessTests.ExportedXmlDepthIsBounded),
            ("Graphical text renders a data block as its declared interface", GraphicalNetworkTextTests.DataBlockInterfaceBecomesText),
            ("Graphical text response carries each text once and writes no empty file", GraphicalNetworkTextTests.ResponseCarriesEachTextOnceAndNoEmptyFile),
            ("Graphical text renders operands, titles and unrendered network languages", GraphicalNetworkTextTests.OperandsTitlesAndUnrenderedNetworks),
            ("Graphical text renders the native LAD/FBD corpus without unresolved references", GraphicalNetworkTextTests.NativeCorpusRendersWithoutUnresolvedReferences),
            ("Cross-reference member filter matches array elements by constant index and range", CrossReferenceMemberFilterTests.ArrayElementsMatchByConstantIndexAndRange),
            ("Cross-reference member filter reports indirect, whole-array and container uses separately", CrossReferenceMemberFilterTests.PossibleUsesAreReportedSeparately),
            ("Cross-reference member filter refuses invalid member paths", CrossReferenceMemberFilterTests.InvalidMemberPathsAreRefused),
            ("Cross-reference reference filter repeats a walk that saw no member source", CrossReferenceMemberFilterTests.ReferenceFilterFallsBackWhenTheMemberIsNotSeen),
            ("Cross-reference member filter finds array elements under qualified native source names", CrossReferenceMemberFilterTests.QualifiedNativeSourceNamesFindArrayElements),
            ("Cross-reference member filter needs a source of the member before an empty result is complete", CrossReferenceMemberFilterTests.EmptyResultsNeedTheMemberSeen),
            ("Cross-reference member, local, operand and element texts name no engineering object", CrossReferenceMemberFilterTests.MemberTextNamesNoObject),
            ("block_interface memberPath keeps only the named member, its subtree and its ancestors", CrossReferenceMemberFilterTests.InterfaceMemberPathKeepsOnlyThePath),
            ("Software object filter matches group chains from the top of each area", SoftwareObjectFilterTests.GroupChainsMatchFromTheTopOfEachArea),
            ("Software object filter matches full group paths and name prefixes", SoftwareObjectFilterTests.FullGroupPathsAndNamePrefixes),
            ("Software group paths have their own bound and are omitted with include", SoftwareObjectFilterTests.GroupPathsHaveTheirOwnBound),
            ("Software namePrefix reaches tags and constants, not only tag-table names", SoftwareObjectFilterTests.NamePrefixReachesTagsAndConstants),
            ("Graphical UId renumbering prediction is a fixed point of every native corpus export", GraphicalUidRenumberingTests.NativeExportsAreFixedPointsOfThePrediction),
            ("Graphical UId renumbering orders an inserted series contact like V21", GraphicalUidRenumberingTests.SeriesContactInsertionIsRenumberedInNativeOrder),
            ("Graphical UId renumbering refuses orders it cannot derive and leaves the document unchanged", GraphicalUidRenumberingTests.UnderivableOrdersAreRefused)
        ];
        if (typedGraphicalOnly) tests = tests.Where(test => test.Name.StartsWith("Typed ", StringComparison.Ordinal)).ToArray();
        if (bridgeOnly) tests = tests.Where(test => test.Name.StartsWith("Bridge ", StringComparison.Ordinal)).ToArray();
        if (registrationOnly) tests = tests.Where(test => test.Name.StartsWith("Openness ", StringComparison.Ordinal)).ToArray();
        if (ownerOnly) tests = tests.Where(test => test.Name.StartsWith("Add-In owner ", StringComparison.Ordinal)).ToArray();
        if (handoffOnly) tests = tests.Where(test => test.Name.StartsWith("Add-In handoff ", StringComparison.Ordinal)).ToArray();
        if (receiverOnly) tests = tests.Where(test => test.Name.StartsWith("Add-In receiver ", StringComparison.Ordinal)).ToArray();
        var failures = 0;
        var timer = Stopwatch.StartNew();
        foreach (var (name, run) in tests)
        {
            try
            {
                await run();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine("FAIL " + name + Environment.NewLine + exception);
            }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} passed in {timer.Elapsed.TotalSeconds:F1}s. No TIA API calls were made.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task FramingUnicode()
    {
        const string source = "Grüße → 温度 🙂";
        using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(source + "\r\n"), 1);
        var reader = new BoundedLineReader(stream, 100);
        Check.Equal(source, await reader.ReadAsync(default));
    }

    private static async Task FramingMultiple()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("first\r\n\nthird\nlast\r\n"));
        var reader = new BoundedLineReader(stream, 20);
        foreach (var expected in new[] { "first", "", "third", "last" })
            Check.Equal(expected, await reader.ReadAsync(default));
    }

    private static async Task FramingLarge()
    {
        var source = new string('x', 8191) + "🙂" + new string('y', 8192);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source + "\nnext\n"));
        var reader = new BoundedLineReader(stream, 20000);
        Check.Equal(source, await reader.ReadAsync(default));
        Check.Equal("next", await reader.ReadAsync(default));
    }

    private static async Task FramingTruncated()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"incomplete\":true}"));
        await Check.ThrowsAsync<EndOfStreamException>(() => new BoundedLineReader(stream, 100).ReadAsync(default));
    }

    private static async Task FramingEnd()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("done\n"));
        var reader = new BoundedLineReader(stream, 100);
        Check.Equal("done", await reader.ReadAsync(default));
        await Check.ThrowsAsync<EndOfStreamException>(() => reader.ReadAsync(default));
    }

    private static async Task FramingLimit()
    {
        using (var exact = new MemoryStream(Encoding.UTF8.GetBytes("ää\n")))
            Check.Equal("ää", await new BoundedLineReader(exact, 4).ReadAsync(default));
        using (var excessive = new FragmentedStream(Encoding.UTF8.GetBytes("ääa\n"), 1))
            await Check.BridgeError("ResponseTooLarge", () => new BoundedLineReader(excessive, 4).ReadAsync(default));
        using (var noNewline = new MemoryStream(new byte[20000]))
            await Check.BridgeError("ResponseTooLarge", () => new BoundedLineReader(noNewline, 100).ReadAsync(default));
    }

    private static async Task FramingInvalidUnicode()
    {
        using var stream = new MemoryStream([0xc3, 0x28, 0x0a]);
        await Check.ThrowsAsync<DecoderFallbackException>(() => new BoundedLineReader(stream, 100).ReadAsync(default));
    }

    private static async Task FramingCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("line\n"));
        await Check.ThrowsAsync<OperationCanceledException>(() => new BoundedLineReader(stream, 100).ReadAsync(cancellation.Token));
    }

    private static Task RequestEnvelope()
    {
        using var document = JsonDocument.Parse(BridgeProtocol.EncodeRequest("request-1", "inspect", new { name = "Überlauf", nested = new { count = 3 } }));
        var root = document.RootElement;
        Check.Equal(BridgeProtocol.Version, root.GetProperty("protocolVersion").GetInt32());
        Check.Equal("request-1", root.GetProperty("id").GetString());
        Check.Equal("inspect", root.GetProperty("operation").GetString());
        Check.Equal("Überlauf", root.GetProperty("arguments").GetProperty("name").GetString());
        Check.Equal(3, root.GetProperty("arguments").GetProperty("nested").GetProperty("count").GetInt32());
        // XML and non-ASCII text travel unescaped (only JSON's own escapes), so native XML keeps about its size in the 4 MiB request.
        const string xml = "<Document a=\"1\">Über & 'x'\n</Document>";
        string frame = BridgeProtocol.EncodeRequest("3", "change_prepare", new { payload = new { xml } });
        Check.Equal(true, frame.Contains("<Document a=\\\"1\\\">Über & 'x'\\n</Document>", StringComparison.Ordinal));
        Check.Equal(false, frame.Contains('\n'));
        using (var xmlDocument = JsonDocument.Parse(frame)) Check.Equal(xml, xmlDocument.RootElement.GetProperty("arguments").GetProperty("payload").GetProperty("xml").GetString());
        Check.Equal((long)Encoding.UTF8.GetByteCount("\"" + "<a>Ü</a>" + "\""), BridgeProtocol.RequestBytes("<a>Ü</a>"));
        using var defaultArgs = JsonDocument.Parse(BridgeProtocol.EncodeRequest("2", "list", null));
        Check.Equal(JsonValueKind.Object, defaultArgs.RootElement.GetProperty("arguments").ValueKind);
        Check.Equal(0, defaultArgs.RootElement.GetProperty("arguments").EnumerateObject().Count());
        return Task.CompletedTask;
    }

    private static Task RequestLimit() => Check.BridgeError("RequestTooLarge", () =>
    {
        BridgeProtocol.EncodeRequest("large", "write", new { text = new string('x', BridgeProtocol.MaxRequestBytes) });
        return Task.CompletedTask;
    });

    // Tool arguments reach EncodeRequest as JsonElement, which keeps repeated names and any depth the MCP layer accepted.
    private static async Task RequestWorkerReadable()
    {
        static JsonElement Parse(string json) { using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 }); return document.RootElement.Clone(); }
        await Check.BridgeError("InvalidRequest", () => { BridgeProtocol.EncodeRequest("1", "sim_write", new { instanceId = 1, writes = Parse("""[{"symbol":"A","symbol":"B","type":"Bool","value":true}]""") }); return Task.CompletedTask; });
        await Check.BridgeError("InvalidRequest", () => { BridgeProtocol.EncodeRequest("1", "change_prepare", new { payload = Parse("""{"name":"A","nested":{"x":1,"x":2}}""") }); return Task.CompletedTask; });
        string deep = string.Concat(Enumerable.Repeat("[", 80)) + string.Concat(Enumerable.Repeat("]", 80));
        await Check.BridgeError("InvalidRequest", () => { BridgeProtocol.EncodeRequest("1", "change_prepare", new { payload = Parse(deep) }); return Task.CompletedTask; });
        // The same name in different objects, and in sibling array rows, is ordinary.
        BridgeProtocol.EncodeRequest("1", "sim_write", new { writes = Parse("""[{"symbol":"A","value":{"symbol":"A"}},{"symbol":"A"}]""") });
        BridgeProtocol.EncodeRequest("1", "change_prepare", new { payload = Parse(string.Concat(Enumerable.Repeat("[", 60)) + string.Concat(Enumerable.Repeat("]", 60))) });
    }

    private static Task ResponseResult()
    {
        var result = BridgeProtocol.DecodeResponse("{\"protocolVersion\":1,\"id\":\"a\",\"success\":true,\"result\":{\"name\":\"轴\",\"values\":[1,2]}}", "a");
        Check.Equal("轴", result.GetProperty("name").GetString());
        Check.Equal(2, result.GetProperty("values")[1].GetInt32());
        Check.Equal(JsonValueKind.Null, BridgeProtocol.DecodeResponse("{\"protocolVersion\":1,\"id\":\"a\",\"success\":true,\"result\":null}", "a").ValueKind);
        return Task.CompletedTask;
    }

    private static async Task ResponseMismatch()
    {
        foreach (var json in new[]
        {
            "{\"protocolVersion\":2,\"id\":\"a\",\"success\":true,\"result\":{}}",
            "{\"protocolVersion\":1,\"id\":\"other\",\"success\":true,\"result\":{}}"
        })
            await Check.BridgeError("ProtocolMismatch", () => Task.FromResult(BridgeProtocol.DecodeResponse(json, "a")));
    }

    private static async Task ResponseMalformed()
    {
        foreach (var json in new[]
        {
            "not json", "null", "[]", "{}", "{\"protocolVersion\":1}",
            "{\"protocolVersion\":\"1\",\"id\":\"a\",\"success\":true,\"result\":{}}",
            "{\"protocolVersion\":2147483648,\"id\":\"a\",\"success\":true,\"result\":{}}",
            "{\"protocolVersion\":1,\"id\":5,\"success\":true,\"result\":{}}",
            "{\"protocolVersion\":1,\"id\":\"a\",\"success\":\"true\",\"result\":{}}",
            "{\"protocolVersion\":1,\"id\":\"a\",\"success\":true}",
            "{\"protocolVersion\":1,\"id\":\"a\",\"success\":false,\"error\":null}",
            "{\"protocolVersion\":1,\"id\":\"a\",\"success\":false,\"error\":{\"code\":4,\"message\":\"bad\"}}"
        })
            await Check.BridgeError("InvalidResponse", () => Task.FromResult(BridgeProtocol.DecodeResponse(json, "a")));
    }

    private static async Task ResponseError()
    {
        var error = await Check.ThrowsAsync<BridgeOperationException>(() => Task.FromResult(BridgeProtocol.DecodeResponse(
            "{\"protocolVersion\":1,\"id\":\"a\",\"success\":false,\"error\":{\"code\":\"ProtectedBlock\",\"message\":\"Cannot access block.\",\"details\":{\"block\":\"FB10\"}}}", "a")));
        Check.Equal("ProtectedBlock", error.Code);
        Check.Equal("Cannot access block.", error.Message);
        Check.Equal("FB10", error.Details!.Value.GetProperty("block").GetString());
    }

    private static async Task BridgeConcurrentCalls()
    {
        await using var fixture = new BridgeFixture();
        var calls = Enumerable.Range(0, 12).Select(index => fixture.Client.CallAsync("echo", new { index, delayMs = 25, name = "Temperatur_ü", values = new[] { index, index + 1 } })).ToArray();
        var results = await Task.WhenAll(calls);
        for (var i = 0; i < results.Length; i++)
        {
            Check.Equal(i, results[i].GetProperty("arguments").GetProperty("index").GetInt32());
            Check.Equal("Temperatur_ü", results[i].GetProperty("arguments").GetProperty("name").GetString());
            Check.Equal(i + 1, results[i].GetProperty("arguments").GetProperty("values")[1].GetInt32());
            Check.Equal(1, results[i].GetProperty("maximumInFlight").GetInt32());
        }
        var events = fixture.Events();
        Check.Equal(1, events.Count(e => e.Kind == "started"));
        var requests = events.Where(e => e.Kind == "request").ToArray();
        Check.Equal(12, requests.Length);
        Check.Equal(12, requests.Select(e => e.Id).Distinct().Count());
    }

    private static async Task BridgeOperationError()
    {
        await using var fixture = new BridgeFixture();
        var error = await Check.ThrowsAsync<BridgeOperationException>(() => fixture.Client.CallAsync("operationError"));
        Check.Equal("ProtectedBlock", error.Code);
        Check.Equal("FB10", error.Details!.Value.GetProperty("block").GetString());
        Check.Equal("still usable", (await fixture.Client.CallAsync("echo", new { value = "still usable" })).GetProperty("arguments").GetProperty("value").GetString());
        Check.Equal(1, fixture.Events().Count(e => e.Kind == "started"));
    }

    private static async Task BridgeInvalidRequest()
    {
        await using var fixture = new BridgeFixture();
        await Check.ThrowsAsync<ArgumentException>(() => fixture.Client.CallAsync(" "));
        await Check.BridgeError("RequestTooLarge", () => fixture.Client.CallAsync("echo", new { text = new string('x', BridgeProtocol.MaxRequestBytes) }));
        Check.Equal(0, fixture.Events().Count);
        await fixture.Client.CallAsync("echo");
    }

    private static async Task BridgeTimeout()
    {
        // Startup shares this deadline. Allow normal Windows process startup
        // under load; the deliberately stalled request still must time out.
        await using var fixture = new BridgeFixture(timeoutSeconds: 5);
        await fixture.Client.CallAsync("echo");
        var stalled = fixture.Client.CallAsync("stall");
        await Check.BridgeError("TimeoutOutcomeUnknown", () => stalled);
        await fixture.AssertInFlightAsync("stall");
        // A reply that never comes keeps its late reply pending; a lost connection faults it, so an admission can never settle as returned.
        var pending = ((BridgeInterruptedException)stalled.Exception!.InnerException!).LateReply;
        Check.Equal(false, pending.IsCompleted);
        await fixture.Client.DisposeAsync();
        try { await pending.WaitAsync(TimeSpan.FromSeconds(60)); throw new InvalidOperationException("A lost connection returned a late reply."); }
        catch (Exception error) when (error is not InvalidOperationException and not TimeoutException) { }
    }

    private static async Task BridgeActiveCancellation()
    {
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("echo");
        using var cancellation = new CancellationTokenSource();
        var stalled = fixture.Client.CallAsync("stall", cancellationToken: cancellation.Token);
        await fixture.WaitForRequestAsync("stall");
        cancellation.Cancel();
        await Check.BridgeError("CancelledOutcomeUnknown", () => stalled);
        await fixture.AssertInFlightAsync("stall");
    }

    private static async Task BridgeLateCompletion()
    {
        // #217: a cancelled request that the worker finishes is recorded, never replayed, and the session continues.
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("echo");
        using var cancellation = new CancellationTokenSource();
        var slow = fixture.Client.CallAsync("echo", new { delayMs = 1500 }, cancellation.Token);
        await BridgeFixture.WaitForAsync(() => fixture.Events().Count(item => item.Kind == "request" && item.Operation == "echo") == 2, "slow echo request");
        cancellation.Cancel();
        await Check.BridgeError("CancelledOutcomeUnknown", () => slow);
        // The interrupted call hands over its pending reply, which the caller can observe without sending anything.
        BridgeInterruptedException interrupted;
        try { await slow; throw new InvalidOperationException("The slow echo was not interrupted."); }
        catch (BridgeInterruptedException error) { interrupted = error; }
        Check.Equal("echo", interrupted.Operation);
        await Check.BridgeError("PreviousOperationRunning", () => fixture.Client.CallAsync("mustNotRun"));
        // The dispatcher's lease release is held and delivered right after the late response, before the next request.
        await Check.BridgeError("PreviousOperationRunning", () => fixture.Client.CallAsync("mutation_end", new { leaseToken = "lease" }));
        // The late reply arrives on its own (the slow echo needs 1.5 s), and it is the worker's real result.
        var reply = await interrupted.LateReply.WaitAsync(TimeSpan.FromSeconds(60));
        Check.Equal(1500, reply.GetProperty("arguments").GetProperty("delayMs").GetInt32());
        Check.Equal(2, fixture.Events().Count(item => item.Kind == "request"));
        for (int attempt = 0; ; attempt++)
        {
            try { await fixture.Client.CallAsync("echo"); break; }
            catch (BridgeException error) when (error.Code == "PreviousOperationRunning" && attempt < 120) { await Task.Delay(250); }
        }
        var order = fixture.Events().Where(item => item.Kind == "request").Select(item => item.Operation).ToArray();
        Check.Equal("echo,echo,mutation_end,echo", string.Join(",", order));
        var late = fixture.Client.LateResponses;
        Check.Equal(1, late.Count);
        Check.Equal("echo", late[0].Operation);
        Check.Equal(true, late[0].Succeeded);
        Check.Equal(3, fixture.Events().Count(item => item.Kind == "request" && item.Operation == "echo"));
        Check.Equal(0, fixture.Events().Count(item => item.Operation == "mustNotRun"));
    }

    private static async Task BridgeHeldCleanupTimeout()
    {
        // A held mutation_end that itself times out becomes the interrupted request: refused, not faulted.
        await using var fixture = new BridgeFixture(timeoutSeconds: 3);
        await fixture.Client.CallAsync("echo");
        await Check.BridgeError("TimeoutOutcomeUnknown", () => fixture.Client.CallAsync("echo", new { delayMs = 3500 }));
        await Check.BridgeError("PreviousOperationRunning", () => fixture.Client.CallAsync("mutation_end", new { leaseToken = "lease", delayMs = 4500 }));
        // The call that delivers the held cleanup waits out its timeout and is refused while the cleanup runs.
        for (int attempt = 0; ; attempt++)
        {
            try { await fixture.Client.CallAsync("mustNotRun"); throw new InvalidOperationException("mustNotRun was sent."); }
            catch (BridgeException error) when (error.Code == "PreviousOperationRunning")
            {
                if (fixture.Events().Any(e => e.Operation == "mutation_end")) break;
                if (attempt >= 120) throw;
                await Task.Delay(100);
            }
        }
        Check.Equal(1, fixture.Client.LateResponses.Count);
        await Check.BridgeError("PreviousOperationRunning", () => fixture.Client.CallAsync("mustNotRun"));
        for (int attempt = 0; ; attempt++)
        {
            try { await fixture.Client.CallAsync("echo"); break; }
            catch (BridgeException error) when (error.Code == "PreviousOperationRunning" && attempt < 120) { await Task.Delay(100); }
        }
        Check.Equal("echo,echo,mutation_end,echo", string.Join(",", fixture.Events().Where(e => e.Kind == "request").Select(e => e.Operation)));
        Check.Equal("echo,mutation_end", string.Join(",", fixture.Client.LateResponses.Select(late => late.Operation)));
    }

    private static async Task BridgeQueueTimeout()
    {
        // The third call queues behind two that each fit the timeout but together exceed it.
        await using var fixture = new BridgeFixture(timeoutSeconds: 5);
        await fixture.Client.CallAsync("echo");
        var first = fixture.Client.CallAsync("echo", new { delayMs = 3500 });
        await BridgeFixture.WaitForAsync(() => fixture.Events().Count(e => e.Kind == "request") == 2, "first slow echo request");
        var second = fixture.Client.CallAsync("echo", new { delayMs = 3500 });
        await Check.BridgeError("QueueTimeout", () => fixture.Client.CallAsync("mustNotRun"));
        await first; await second;
        await fixture.Client.CallAsync("echo");
        Check.Equal(0, fixture.Events().Count(e => e.Operation == "mustNotRun"));
    }

    private sealed class HeldBridge : IBridgeClient
    {
        public readonly TaskCompletionSource<JsonElement> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<string> Calls = [];
        public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        { lock (Calls) Calls.Add(operation); return Release.Task; }
    }

    // Every engineering tool goes through the dispatcher, whose gate is held for the whole native call; without its own
    // bound a second call never reached the bridge's QueueTimeout.
    private static async Task DispatcherQueueTimeout()
    {
        string root = Path.Combine(Path.GetTempPath(), "tia-mcp-dispatcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var native = new HeldBridge();
            var dispatcher = new TiaMcp.Core.WatchTables.WatchTableDispatcher(native, root, queueTimeout: TimeSpan.FromMilliseconds(300));
            var running = dispatcher.CallAsync("slow_operation");
            await BridgeFixture.WaitForAsync(() => { lock (native.Calls) return native.Calls.Count == 1; }, "the first call to reach the worker");
            await Check.BridgeError("QueueTimeout", () => dispatcher.CallAsync("mustNotRun"));
            await Check.BridgeError("QueueTimeout", () => dispatcher.CallAsync("engineering_operation_status", new { operationId = "x" }));
            lock (native.Calls) Check.Equal(1, native.Calls.Count);
            native.Release.SetResult(JsonSerializer.SerializeToElement(new { ok = true }));
            await running;
            await dispatcher.CallAsync("after"); // The gate was released and later calls run.
            lock (native.Calls) Check.Equal(2, native.Calls.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task BridgeSeparateQueueTimeout()
    {
        // Operation timeout 10 s, queue wait 1 s: the queued call gives up first, the running one is untouched.
        await using var fixture = new BridgeFixture(timeoutSeconds: 10, queueTimeoutSeconds: 1);
        await fixture.Client.CallAsync("echo");
        var running = fixture.Client.CallAsync("echo", new { delayMs = 2500 });
        await BridgeFixture.WaitForAsync(() => fixture.Events().Count(e => e.Kind == "request") == 2, "slow echo request");
        await Check.BridgeError("QueueTimeout", () => fixture.Client.CallAsync("mustNotRun"));
        await running;
        Check.Equal(0, fixture.Events().Count(e => e.Operation == "mustNotRun"));
    }

    private static async Task BridgeLongOperationTimeout()
    {
        await using var fixture = new BridgeFixture(timeoutSeconds: 1, longTimeoutSeconds: 8);
        await fixture.Client.CallAsync("project_open", new { delayMs = 2500 });
        await Check.BridgeError("TimeoutOutcomeUnknown", () => fixture.Client.CallAsync("echo", new { delayMs = 2500 }));
    }

    private static async Task BridgeAdmittedDispatchDeadline()
    {
        // An admitted mutation reaches the worker as mutation_dispatch. A long kind's dispatch outlasts the 1 s timeout, whether
        // mutation_begin is the dispatcher's object or a JSON object a decorator forwards; a short admitted kind keeps 1 s.
        await using var fixture = new BridgeFixture(timeoutSeconds: 1, longTimeoutSeconds: 8);
        var dispatch = new { leaseToken = "synthetic-lease", scopeSha256 = new string('a', 64), delayMs = 2500 };
        await fixture.Client.CallAsync("mutation_begin", new { operation = "change_apply", arguments = new { changeId = "synthetic" } });
        await fixture.Client.CallAsync("mutation_dispatch", dispatch);
        await fixture.Client.CallAsync("mutation_end", new { leaseToken = "synthetic-lease" });
        await fixture.Client.CallAsync("mutation_begin", new JsonObject { ["operation"] = "scratch_create", ["arguments"] = new JsonObject() });
        await fixture.Client.CallAsync("mutation_dispatch", dispatch);
        await fixture.Client.CallAsync("mutation_end", new { leaseToken = "synthetic-lease" });
        // Last, as it leaves the dispatch in flight.
        await fixture.Client.CallAsync("mutation_begin", new { operation = "library_open", arguments = new { path = "synthetic" } });
        await Check.BridgeError("TimeoutOutcomeUnknown", () => fixture.Client.CallAsync("mutation_dispatch", dispatch));
    }

    private static async Task BridgeQueuedCancellation()
    {
        await using var fixture = new BridgeFixture();
        var first = fixture.Client.CallAsync("echo", new { delayMs = 300 });
        await fixture.WaitForRequestAsync("echo");
        using var cancellation = new CancellationTokenSource();
        var queued = fixture.Client.CallAsync("mustNotRun", cancellationToken: cancellation.Token);
        cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => queued);
        await first;
        await fixture.Client.CallAsync("echo");
        Check.Equal(0, fixture.Events().Count(e => e.Operation == "mustNotRun"));
        Check.Equal(1, fixture.Events().Count(e => e.Kind == "started"));
    }

    private static async Task BridgePreCancelled()
    {
        await using var fixture = new BridgeFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => fixture.Client.CallAsync("echo", cancellationToken: cancellation.Token));
        Check.Equal(0, fixture.Events().Count);
        await fixture.Client.CallAsync("echo");
    }

    private static async Task BridgeTerminalFault(string operation, string code)
    {
        await using var fixture = new BridgeFixture();
        await Check.BridgeError(code, () => fixture.Client.CallAsync(operation));
        await fixture.AssertRecoversAsync(operation);
    }

    private static async Task BridgeImpostor()
    {
        await using var fixture = new BridgeFixture(delegateConnection: true);
        await Check.BridgeError("WorkerPeerMismatch", () => fixture.Client.CallAsync("mustNotBeSent", new { secret = "synthetic-private-payload" }));
        // Nothing was sent, so the bridge is not faulted: the next call launches a fresh worker and verifies it again.
        await Check.BridgeError("WorkerPeerMismatch", () => fixture.Client.CallAsync("mustNotBeSent"));
        await fixture.Client.DisposeAsync();
        Check.Equal<bool?>(true, fixture.Client.WorkerShutdownSucceeded);
        await BridgeFixture.WaitForAsync(() => fixture.Events().Count(e => e.Kind == "launcherStopped") == 2, "both launchers stopped");
        var events = fixture.Events();
        Check.Equal(2, events.Count(e => e.Kind == "launcherStarted"));
        Check.Equal(2, events.Count(e => e.Kind == "started"));
        Check.Equal(2, events.Count(e => e.Kind == "stopped"));
        Check.Equal(false, events.Where(e => e.Kind == "launcherStarted").Select(e => e.Id).Intersect(events.Where(e => e.Kind == "started").Select(e => e.Id)).Any());
        Check.Equal(0, events.Count(e => e.Kind == "request"));
    }

    private static async Task BridgePeerExit()
    {
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("echo");
        using var worker = Process.GetProcessById(int.Parse(fixture.Events().Single(e => e.Kind == "started").Id!, CultureInfo.InvariantCulture));
        _ = worker.SafeHandle;
        await fixture.Client.CallAsync("exitAfterReply");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.WaitForExitAsync(deadline.Token);
        await Check.BridgeError("WorkerExited", () => fixture.Client.CallAsync("mustNotBeSent"));
        // The refused request never reached a worker, so it is not replayed; the next call starts a fresh worker.
        await fixture.Client.CallAsync("echo");
        var events = fixture.Events();
        Check.Equal(2, events.Count(e => e.Kind == "started"));
        Check.Equal("echo,exitAfterReply,echo", string.Join(",", events.Where(e => e.Kind == "request").Select(e => e.Operation)));
    }

    private static async Task BridgeOwnerObservation()
    {
        await using var fixture = new BridgeFixture();
        string artifacts = Path.Combine(Path.GetTempPath(), "TiaMcpOwnerAbsent-" + Guid.NewGuid().ToString("N"));
        try
        {
            IBridgeClient dispatcher = new TiaMcp.Core.WatchTables.WatchTableDispatcher(fixture.Client, artifacts);
            await Check.BridgeError("AddInOwnerUnavailable", () => fixture.Client.CallAsync("addin_owner_context"));
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Check.BridgeError("AddInOwnerUnavailable", () => dispatcher.CallAsync("addin_owner_context"))));
            Check.Equal(0, fixture.Events().Count);
            Check.Equal(0, Directory.GetFiles(artifacts, "*", SearchOption.AllDirectories).Length);
            // Explicit work may establish the owner while an observation waits behind it.
            var explicitWork = dispatcher.CallAsync("echo", new { delayMs = 200 });
            await fixture.WaitForRequestAsync("echo");
            var observed = dispatcher.CallAsync("addin_owner_context");
            await Task.WhenAll(explicitWork, observed);
            await dispatcher.CallAsync("addin_owner_context");
            Check.Equal(1, fixture.Events().Count(e => e.Kind == "started"));
            Check.Equal(2, fixture.Events().Count(e => e.Operation == "addin_owner_context"));
            Check.Equal(0, Directory.GetFiles(artifacts, "*", SearchOption.AllDirectories).Length);
        }
        finally
        {
            foreach (string name in new[] { "engineering-admissions", "engineering-operations" })
                if (Directory.Exists(Path.Combine(artifacts, name))) Directory.Delete(Path.Combine(artifacts, name));
            if (Directory.Exists(artifacts)) Directory.Delete(artifacts);
        }
    }

    private static async Task BridgeOwnerRefusals()
    {
        await using var disabled = new BridgeClient(new BridgeOptions("absent.exe", Disabled: true));
        await Check.BridgeError("NativeWorkersDisabled", () => disabled.CallAsync("addin_owner_context"));
        await using var fixture = new BridgeFixture();
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => fixture.Client.CallAsync("addin_owner_context", cancellationToken: cancelled.Token));
        Check.Equal(0, fixture.Events().Count);
        await fixture.Client.CallAsync("echo");
        using var worker = Process.GetProcessById(int.Parse(fixture.Events().Single(e => e.Kind == "started").Id!, CultureInfo.InvariantCulture));
        _ = worker.SafeHandle;
        await fixture.Client.CallAsync("exitAfterReply");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.WaitForExitAsync(deadline.Token);
        await Check.BridgeError("WorkerExited", () => fixture.Client.CallAsync("addin_owner_context"));
        await Check.BridgeError("AddInOwnerUnavailable", () => fixture.Client.CallAsync("addin_owner_context"));
        Check.Equal(0, fixture.Events().Count(e => e.Operation == "addin_owner_context"));
        Check.Equal(1, fixture.Events().Count(e => e.Kind == "started"));
        await fixture.Client.DisposeAsync();
        await Check.ThrowsAsync<ObjectDisposedException>(() => fixture.Client.CallAsync("addin_owner_context"));
    }

    private static async Task BridgeEarlyExit()
    {
        await using var client = new BridgeClient(new BridgeOptions(BridgeFixture.DotnetPath(), TimeoutSeconds: 5,
            WorkerPrefixArguments: [Assembly.GetExecutingAssembly().Location, "--fake-worker", "--exit-before-connect"]));
        await Check.BridgeError("WorkerExited", () => client.CallAsync("echo"));
        // No request was sent: a later call launches a new worker instead of reporting BridgeFaulted.
        await Check.BridgeError("WorkerExited", () => client.CallAsync("echo"));
    }

    private static async Task BridgeConnectTimeout()
    {
        await using var client = new BridgeClient(new BridgeOptions(BridgeFixture.DotnetPath(), TimeoutSeconds: 1,
            WorkerPrefixArguments: [Assembly.GetExecutingAssembly().Location, "--fake-worker", "--never-connect"]));
        // A worker that never connects received nothing: the outcome is known and the bridge stays usable.
        await Check.BridgeError("WorkerConnectTimeout", () => client.CallAsync("echo"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Check.ThrowsAsync<OperationCanceledException>(() => client.CallAsync("echo", cancellationToken: cancellation.Token));
        await Check.BridgeError("WorkerConnectTimeout", () => client.CallAsync("echo"));
    }

    private static async Task BridgeMissingWorker()
    {
        await using var client = new BridgeClient(new BridgeOptions(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.exe")));
        await Check.BridgeError("WorkerNotFound", () => client.CallAsync("echo"));
        await Check.BridgeError("WorkerNotFound", () => client.CallAsync("echo"));
    }

    private static async Task BridgeDisabled()
    {
        await using var client = new BridgeClient(new BridgeOptions(BridgeFixture.DotnetPath(), Disabled: true));
        await Check.BridgeError("NativeWorkersDisabled", () => client.CallAsync("discover"));
        await Check.BridgeError("NativeWorkersDisabled", () => client.CallAsync("sim_status"));
        await client.DisposeAsync();
        Check.Equal<bool?>(true, client.WorkerShutdownSucceeded);
        await Check.ThrowsAsync<ObjectDisposedException>(() => client.CallAsync("echo"));
    }

    private static async Task BridgeDisposed()
    {
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("echo");
        await fixture.Client.DisposeAsync();
        await fixture.Client.DisposeAsync();
        await Check.ThrowsAsync<ObjectDisposedException>(() => fixture.Client.CallAsync("echo"));
    }

    private static async Task BridgeShutdownSuccess()
    {
        await using var unused = new BridgeClient(new BridgeOptions("nonexistent-unused-worker.exe"));
        Check.Equal<bool?>(null, unused.WorkerShutdownSucceeded);
        await unused.DisposeAsync();
        Check.Equal<bool?>(true, unused.WorkerShutdownSucceeded);
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("echo");
        await fixture.Client.DisposeAsync();
        Check.Equal<bool?>(true, fixture.Client.WorkerShutdownSucceeded);
    }

    private static async Task BridgeShutdownFailure()
    {
        await using var fixture = new BridgeFixture();
        await fixture.Client.CallAsync("exitOnShutdown");
        await fixture.Client.DisposeAsync();
        Check.Equal<bool?>(false, fixture.Client.WorkerShutdownSucceeded);
        await fixture.Client.DisposeAsync();
        Check.Equal<bool?>(false, fixture.Client.WorkerShutdownSucceeded);
    }
}

internal sealed class FragmentedStream(byte[] bytes, int chunkSize) : MemoryStream(bytes)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        base.ReadAsync(buffer[..Math.Min(chunkSize, buffer.Length)], cancellationToken);
}

internal static class Check
{
    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected <{expected}>, actual <{actual}>.");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException("Expected exception " + typeof(T).Name + ".");
    }

    public static async Task BridgeError(string code, Func<Task> action)
    {
        var exception = await ThrowsAsync<BridgeException>(action);
        Equal(code, exception.Code);
    }
}
