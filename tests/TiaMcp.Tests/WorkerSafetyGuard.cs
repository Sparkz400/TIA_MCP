using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace TiaMcp.Tests;

/// <summary>
/// Reads PE/CLI metadata only. Never loads the worker or any Siemens assembly.
/// TiaPortalProcess.Dispose terminates the represented TIA process, so
/// discovery/attachment descriptors stay inside a disposal-free boundary.
/// The separate qualification owner can close only a Portal it constructs itself.
/// </summary>
internal static class WorkerSafetyGuard
{
    private const string Boundary = "TiaMcp.Openness.V21.PortalProcesses";
    private const string ProcessType = "Siemens.Engineering.TiaPortalProcess";
    // TiaPortalSession.Dispose disconnects another Openness client: sessions are read only inside the boundary.
    private const string SessionType = "Siemens.Engineering.TiaPortalSession";
    private const string OwnedBoundary = "TiaMcp.Openness.V21.OwnedQualificationPortal";
    private const string PortalType = "Siemens.Engineering.TiaPortal";
    private static readonly IReadOnlyDictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value);

    internal static void Verify(string path)
    {
        Verify(path, Boundary, ProcessType, inspectOutsideBoundary: true, OwnedBoundary, PortalType);
        VerifyNoExportCall(path, "Siemens.Engineering.Hmi.TextGraphicList.GraphicList");
        VerifyNoSafetyWeakening(path);
        VerifyCrossReferenceObjectReads(path);
        VerifyDriveOnlineCalls(path);
    }

    // Online drive functions, in metadata. The worker never asks a drive for a factory reset and never reads its security
    // (UMAC, data protection) settings online; the two calls that persist or import a drive's state each have one caller, lambdas
    // inside it included: the RAM-to-ROM copy (drive_online_ram_to_rom) and the parameter upload (drive_online_upload).
    internal static readonly string[] DriveNamespaces = ["Siemens.Engineering.MC.Drives.DFI.", "Siemens.Engineering.MC.Drives.", "Siemens.Engineering.Upload."];

    internal static readonly string[] DriveCallsForbidden = ["DriveDomainFunctions.PerformFactoryReset", "OnlineDriveObject.get_Security"];

    internal static readonly (string Method, string Call)[] DriveCallersAllowed =
    [
        ("TiaMcp.Openness.V21.OpennessSession.DriveOnlineRamToRom", "DriveDomainFunctions.PerformRAMtoROMCopyAllDriveObject"),
        ("TiaMcp.Openness.V21.OpennessSession.DriveOnlineUpload", "ParameterUploadProvider.ParameterUpload"),
    ];

    internal static void VerifyDriveOnlineCalls(string path) => VerifyDriveOnlineCalls(path, "TiaMcp.Openness.V21.", DriveNamespaces, DriveCallersAllowed);

    /// <summary>A call under scope to a member of DriveCallsForbidden, or to a member of DriveCallersAllowed from a method that is not
    /// allowed it, on a type in nativeNamespaces, is a violation.</summary>
    internal static void VerifyDriveOnlineCalls(string path, string scope, IReadOnlyCollection<string> nativeNamespaces, IReadOnlyCollection<(string Method, string Call)> allowed)
    {
        var violations = new List<string>();
        var restricted = DriveCallersAllowed.Select(a => a.Call).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var (root, method, description) in ScopedCalls(path, scope))
        {
            bool Calls(string member) => nativeNamespaces.Any(space => description.StartsWith(space + member + "(", StringComparison.Ordinal));
            foreach (var member in DriveCallsForbidden.Where(Calls)) violations.Add(method + " calls " + member + ", which the worker never calls");
            foreach (var member in restricted.Where(Calls))
                if (!allowed.Contains((root, member))) violations.Add(method + " calls " + member + " outside its one reviewed caller");
        }
        if (violations.Count > 0)
            throw new InvalidOperationException("The worker reaches drive functions outside their reviewed callers:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    /// <summary>Every call made by the methods of the types under scope: the method it belongs to (a lambda or local function named
    /// for its outer method), the calling method itself and the call target's description.</summary>
    private static List<(string Root, string Method, string Description)> ScopedCalls(string path, string scope)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = new TypeNames(metadata);
        var calls = new List<(string, string, string)>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var owner = names.Name(typeHandle);
            if (!owner.StartsWith(scope, StringComparison.Ordinal)) continue;
            foreach (var methodHandle in metadata.GetTypeDefinition(typeHandle).GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0) continue;
                var name = metadata.GetString(method.Name);
                var outer = name.StartsWith('<') && name.IndexOf('>') > 1 ? name[1..name.IndexOf('>')] : name;
                var last = owner.LastIndexOf('+');
                var root = last > 0 && owner[(last + 1)..].StartsWith('<') ? owner[..last] : owner;
                foreach (var instruction in TokenInstructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? []))
                {
                    var target = names.Describe(instruction.Handle);
                    if (target.MethodName is not null) calls.Add((root + "." + outer, owner + "." + name, target.Description));
                }
            }
        }
        return calls;
    }

    // TIA V21 ends its own process when a cross-reference source with no engineering object behind it is asked for one: its
    // diagnostic report shows XRefSourceObjectBrowsable.get_UnderlyingObject failing with ArgumentNullException ("browsable"),
    // and the Openness client receives NonRecoverableException (docs/verification/xref-whole-db-20261208.md). A worker method
    // may make one of these reads only when the pair is listed below; the walks read the native text properties alone.
    internal const string CrossReferenceNamespace = "Siemens.Engineering.CrossReference.";

    internal static readonly string[] CrossReferenceObjectReads =
        ["SourceObject.get_UnderlyingObject", "ReferenceObject.get_UnderlyingObject", "Location.get_ReferencedAs"];

    // The two helpers every walk asks through (the analysis tools, hmi_references, the library update edges). Each reads its link
    // only after TIA's text shows an object behind it: never a nested or member source, never a member, local, operand or element
    // reference (CrossReferenceMemberFilter.IsMemberText). Location.ReferencedAs has no reader.
    internal static readonly (string Method, string Read)[] CrossReferenceObjectReadersAllowed =
    [
        ("TiaMcp.Openness.V21.OpennessSession.CrossReferenceSourceObject", "SourceObject.get_UnderlyingObject"),
        ("TiaMcp.Openness.V21.OpennessSession.CrossReferenceTargetObject", "ReferenceObject.get_UnderlyingObject"),
    ];

    internal static void VerifyCrossReferenceObjectReads(string path) =>
        VerifyCrossReferenceObjectReads(path, "TiaMcp.Openness.V21.", CrossReferenceNamespace, CrossReferenceObjectReadersAllowed);

    /// <summary>Every method of the types under scope (compiler-generated lambdas included, named for the method they come from)
    /// that calls one of CrossReferenceObjectReads on nativeTypes, unless that method and read are allowed as a pair, is a violation.</summary>
    internal static void VerifyCrossReferenceObjectReads(string path, string scope, string nativeTypes, IReadOnlyCollection<(string Method, string Read)> allowed)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = new TypeNames(metadata);
        var violations = new List<string>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var owner = names.Name(typeHandle);
            if (!owner.StartsWith(scope, StringComparison.Ordinal)) continue;
            foreach (var methodHandle in metadata.GetTypeDefinition(typeHandle).GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0) continue;
                var name = metadata.GetString(method.Name);
                // A lambda or local function is named <Outer>b__0 or <Outer>g__Local|0_0, on the type itself or in a compiler-generated
                // nested class (<>c, <>c__DisplayClass0_0) of it.
                var outer = name.StartsWith('<') && name.IndexOf('>') > 1 ? name[1..name.IndexOf('>')] : name;
                var last = owner.LastIndexOf('+');
                var root = last > 0 && owner[(last + 1)..].StartsWith('<') ? owner[..last] : owner;
                foreach (var instruction in TokenInstructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? []))
                {
                    var target = names.Describe(instruction.Handle);
                    if (target.MethodName is null) continue;
                    var read = CrossReferenceObjectReads.FirstOrDefault(r => target.Description.StartsWith(nativeTypes + r + "(", StringComparison.Ordinal));
                    if (read is not null && !allowed.Contains((root + "." + outer, read))) violations.Add(owner + "." + name + " reads " + read);
                }
            }
        }
        if (violations.Count > 0)
            throw new InvalidOperationException("The worker reads cross-reference object links that can end TIA Portal (read the native text properties instead):" +
                Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    // The safety policy, in metadata: a call into Siemens.Engineering.Safety (the safety administration, settings, runtime groups,
    // signatures and printout) must be a property getter or one of the members below. So the worker may read, enumerate, print and log
    // on to and off from the safety offline program (an F-block change), and regenerate a runtime group's global F-I/O status block
    // (safety_fio_status_block_generate: acknowledged, compiled, reviewed and accepted in TIA like an F-block change), but never sets,
    // changes or revokes the safety password, allows disabling safety mode, writes a safety setting, the block number ranges or a runtime
    // group, creates or deletes a runtime group, cleans up the F-compile result or confirms a safety program download. A call through
    // the generic IEngineeringObject interface names that interface, not the safety type, and is outside this check.
    internal const string SafetyNamespace = "Siemens.Engineering.Safety.";

    internal static readonly string[] SafetyCallsAllowed =
    [
        "GetEnumerator", "Find", "Contains", "IndexOf", "Equals", "GetHashCode", "ToString",
        "LoginToSafetyOfflineProgram", "LogoffFromSafetyOfflineProgram", "Print", "GenerateGlobalFIOStatusBlock",
    ];

    /// <summary>Null when a call target is allowed, else why not. description is TypeNames.Describe's "Type.Member(Parameters):Return".</summary>
    internal static string? SafetyCallRefusal(string description, string methodName)
    {
        if (!description.StartsWith(SafetyNamespace, StringComparison.Ordinal)) return null;
        if (methodName.StartsWith("get_", StringComparison.Ordinal) || SafetyCallsAllowed.Contains(methodName, StringComparer.Ordinal)) return null;
        return "calls " + description + ", which is not a reviewed read, login, logoff, printout or F-I/O status block generation of the safety program";
    }

    internal static void VerifyNoSafetyWeakening(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = new TypeNames(metadata);
        var violations = new List<string>();
        foreach (var methodHandle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(methodHandle);
            if (method.RelativeVirtualAddress == 0) continue;
            foreach (var instruction in TokenInstructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? []))
            {
                var target = names.Describe(instruction.Handle);
                if (target.MethodName is null) continue;
                if (SafetyCallRefusal(target.Description, target.MethodName) is string refusal)
                    violations.Add(names.Name(method.GetDeclaringType()) + "." + metadata.GetString(method.Name) + " " + refusal);
            }
        }
        if (violations.Count > 0) throw new InvalidOperationException("The worker weakens safety protection:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    // Metadata only: cover every compiled helper/lambda, including inspection exports.
    // Do not load Siemens or execute a native call to prove this containment boundary.
    private static void VerifyNoExportCall(string path, string nativeType)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = new TypeNames(metadata);
        foreach (var methodHandle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(methodHandle);
            if (method.RelativeVirtualAddress == 0) continue;
            foreach (var instruction in TokenInstructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? []))
            {
                var target = names.Describe(instruction.Handle);
                if (target.MethodName == "Export" && target.Description.StartsWith(nativeType + ".Export(", StringComparison.Ordinal))
                    throw new InvalidOperationException("Blocked native graphic-list export is still reachable: " +
                        names.Name(method.GetDeclaringType()) + "." + metadata.GetString(method.Name) + " -> " + target.Description);
            }
        }
    }

    private static void Verify(string path, string boundary, string processType, bool inspectOutsideBoundary, string? ownedBoundary = null, string? portalType = null)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = new TypeNames(metadata);
        var boundaryFound = false;
        var ownedFound = ownedBoundary is null;
        var violations = new List<string>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var owner = names.Name(typeHandle);
            var inside = owner == boundary || owner.StartsWith(boundary + "+", StringComparison.Ordinal);
            var owned = owner == ownedBoundary;
            if (owner == boundary) boundaryFound = true;
            if (!inside && !owned && !inspectOutsideBoundary) continue;
            var type = metadata.GetTypeDefinition(typeHandle);
            if (owned)
            {
                ownedFound = true;
                VerifyOwnedCreator(pe, metadata, names, type, owner, portalType!, processType, violations);
            }
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                var methodName = owner + "." + metadata.GetString(method.Name);
                var signature = method.DecodeSignature(names, null);
                if (Mentions(signature, processType))
                    violations.Add(methodName + " exposes a raw process descriptor in its signature.");
                if (!inside && Mentions(signature, SessionType))
                    violations.Add(methodName + " exposes another client's Openness session outside " + boundary + ".");
                if (method.RelativeVirtualAddress == 0) continue;
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
                foreach (var instruction in TokenInstructions(il))
                {
                    var target = names.Describe(instruction.Handle);
                    var disposal = target.MethodName is "Dispose" or "DisposeAsync";
                    if (inside && disposal)
                        violations.Add($"{methodName} IL_{instruction.Offset:x4} invokes disposal: {target.Description}.");
                    else if (!inside && !owned && target.Description.Contains(processType, StringComparison.Ordinal))
                        violations.Add($"{methodName} IL_{instruction.Offset:x4} accesses a raw process descriptor outside {boundary}: {target.Description}.");
                    else if (!inside && target.Description.Contains(SessionType, StringComparison.Ordinal))
                        violations.Add($"{methodName} IL_{instruction.Offset:x4} accesses another client's Openness session outside {boundary}: {target.Description}.");
                }
            }
            foreach (var fieldHandle in type.GetFields())
            {
                var field = metadata.GetFieldDefinition(fieldHandle);
                var fieldType = field.DecodeSignature(names, null);
                if (fieldType.Contains(processType, StringComparison.Ordinal))
                    violations.Add(owner + "." + metadata.GetString(field.Name) + " retains a raw process descriptor in a field.");
                if (fieldType.Contains(SessionType, StringComparison.Ordinal))
                    violations.Add(owner + "." + metadata.GetString(field.Name) + " retains another client's Openness session in a field.");
            }
        }
        if (!boundaryFound) violations.Add("Required descriptor boundary is missing: " + boundary + ".");
        if (!ownedFound) violations.Add("Required owned qualification boundary is missing: " + ownedBoundary + ".");
        if (violations.Count > 0)
            throw new InvalidOperationException("Unsafe worker process lifetime:\n" + string.Join("\n", violations));
    }

    // This exception is structural: no injected Portal/PID, one readonly Portal
    // created by a parameterless constructor, no attachment/discovery/helpers,
    // and raw process access only while closing that retained owned connection.
    private static void VerifyOwnedCreator(PEReader pe, MetadataReader metadata, TypeNames names,
        TypeDefinition type, string owner, string portalType, string processType, List<string> violations)
    {
        int constructors = 0, creations = 0, processCloses = 0, portalFields = 0;
        if ((type.Attributes & TypeAttributes.Sealed) == 0) violations.Add(owner + " must be sealed.");
        foreach (var handle in type.GetFields())
        {
            var field = metadata.GetFieldDefinition(handle);
            var fieldType = field.DecodeSignature(names, null);
            if (fieldType == portalType)
            {
                portalFields++;
                if ((field.Attributes & FieldAttributes.InitOnly) == 0 || (field.Attributes & FieldAttributes.Static) != 0)
                    violations.Add(owner + " must retain one readonly instance Portal.");
            }
            else if (fieldType != "Boolean") violations.Add(owner + " has an unexpected ownership field.");
        }
        foreach (var handle in type.GetMethods())
        {
            var method = metadata.GetMethodDefinition(handle);
            var name = metadata.GetString(method.Name);
            var signature = method.DecodeSignature(names, null);
            if (name is not (".ctor" or "get_Connection" or "Dispose") || signature.ParameterTypes.Length != 0 ||
                (method.Attributes & MethodAttributes.Static) != 0)
                violations.Add(owner + "." + name + " permits an unreviewed ownership entry point.");
            if (name == ".ctor") constructors++;
            if (method.RelativeVirtualAddress == 0) { violations.Add(owner + " has no auditable body."); continue; }
            foreach (var instruction in TokenInstructions(pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? []))
            {
                var target = names.Describe(instruction.Handle);
                if (target.MethodName is null) continue;
                if (target.Description.StartsWith(portalType + "..ctor(", StringComparison.Ordinal) && name == ".ctor" && instruction.Opcode == OpCodes.Newobj)
                    creations++;
                else if (target.Description == "System.Object..ctor():Void" && name == ".ctor") { }
                else if (target.Description == portalType + ".GetCurrentProcess():" + processType && name == "Dispose") { }
                else if (target.Description == portalType + ".Dispose():Void" && name == "Dispose") { }
                else if (target.Description == processType + ".Dispose():Void" && name == "Dispose") processCloses++;
                else violations.Add(owner + "." + name + " invokes an unreviewed ownership dependency: " + target.Description);
            }
        }
        if (constructors != 1 || creations != 1 || processCloses != 1 || portalFields != 1)
            violations.Add(owner + " must create and close exactly its own retained Portal.");
    }

    private static bool Mentions(MethodSignature<string> signature, string type) =>
        signature.ReturnType.Contains(type, StringComparison.Ordinal) ||
        signature.ParameterTypes.Any(parameter => parameter.Contains(type, StringComparison.Ordinal));

    private static IEnumerable<(int Offset, EntityHandle Handle, OpCode Opcode)> TokenInstructions(byte[] il)
    {
        var offset = 0;
        while (offset < il.Length)
        {
            var start = offset;
            short value = il[offset++];
            if (value == 0xfe)
            {
                if (offset >= il.Length) throw new BadImageFormatException("Truncated IL opcode.");
                value = unchecked((short)(0xfe00 | il[offset++]));
            }
            if (!OpCodesByValue.TryGetValue(value, out var opcode)) throw new BadImageFormatException("Unknown IL opcode.");
            var size = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineI or OperandType.ShortInlineBrTarget or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => SwitchBytes(il, offset),
                _ => 4
            };
            if (size < 0 || offset + size > il.Length) throw new BadImageFormatException("Truncated IL operand.");
            if (opcode.OperandType is OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok or OperandType.InlineField)
                yield return (start, MetadataTokens.EntityHandle(BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4))), opcode);
            offset += size;
        }
    }

    private static int SwitchBytes(byte[] il, int offset)
    {
        if (offset + 4 > il.Length) throw new BadImageFormatException("Truncated switch operand.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
        if (count < 0) throw new BadImageFormatException("Invalid switch operand.");
        return checked(4 + count * 4);
    }

    internal static Task TestsAcceptSafe()
    {
        VerifyFixture(typeof(SafetyFixtures.Safe));
        VerifyOwnedFixture(typeof(SafetyFixtures.OwnedPortal));
        VerifyNoExportCall(Assembly.GetExecutingAssembly().Location, "Siemens.Engineering.Hmi.TextGraphicList.GraphicList");
        return Task.CompletedTask;
    }

    internal static async Task TestsRejectUnsafe()
    {
        await Check.ThrowsAsync<InvalidOperationException>(() =>
        {
            VerifyNoExportCall(Assembly.GetExecutingAssembly().Location, typeof(SafetyFixtures.GraphicList).FullName!);
            return Task.CompletedTask;
        });
        foreach (var type in new[] { typeof(SafetyFixtures.ExplicitDispose), typeof(SafetyFixtures.UsingDispose), typeof(SafetyFixtures.NestedDispose), typeof(SafetyFixtures.EscapingDescriptor) })
            await Check.ThrowsAsync<InvalidOperationException>(() =>
            {
                VerifyFixture(type);
                return Task.CompletedTask;
            });
        foreach (var type in new[] { typeof(SafetyFixtures.InjectedPortal), typeof(SafetyFixtures.AttachedPortal), typeof(SafetyFixtures.MutablePortal) })
            await Check.ThrowsAsync<InvalidOperationException>(() =>
            {
                VerifyOwnedFixture(type);
                return Task.CompletedTask;
            });
    }

    private const string XrefNative = "TiaMcp.Tests.CrossReferenceFixtures+Native+";

    internal static Task CrossReferenceGuardAcceptsTextReads()
    {
        var path = Assembly.GetExecutingAssembly().Location;
        VerifyCrossReferenceObjectReads(path, "TiaMcp.Tests.CrossReferenceFixtures+TextOnly", XrefNative, []);
        // An allowed reader may make its read, also from a lambda the compiler moved into a display class.
        VerifyCrossReferenceObjectReads(path, "TiaMcp.Tests.CrossReferenceFixtures+Allowed", XrefNative,
            [("TiaMcp.Tests.CrossReferenceFixtures+Allowed.Walk", "SourceObject.get_UnderlyingObject")]);
        return Task.CompletedTask;
    }

    internal static async Task CrossReferenceGuardRejectsObjectReads()
    {
        var path = Assembly.GetExecutingAssembly().Location;
        (string, string)[] sourceOnly = [("TiaMcp.Tests.CrossReferenceFixtures+Allowed.Walk", "SourceObject.get_UnderlyingObject"),
            ("TiaMcp.Tests.CrossReferenceFixtures+OtherRead.Walk", "SourceObject.get_UnderlyingObject")];
        // OtherRead is allowed its source read only, and also reads a reference's link; Allowed is allowed nothing here.
        foreach (var (scope, allowed) in new (string, (string, string)[])[] { ("SourceLink", sourceOnly), ("ReferenceLink", sourceOnly), ("ReferencedAs", sourceOnly),
            ("LambdaLink", sourceOnly), ("Allowed", []), ("OtherRead", sourceOnly) })
        {
            var error = await Check.ThrowsAsync<InvalidOperationException>(() =>
            {
                VerifyCrossReferenceObjectReads(path, "TiaMcp.Tests.CrossReferenceFixtures+" + scope, XrefNative, allowed);
                return Task.CompletedTask;
            });
            Check.Equal(true, error.Message.Contains("can end TIA Portal", StringComparison.Ordinal));
            if (scope == "OtherRead")
                Check.Equal(true, error.Message.Contains("reads ReferenceObject.get_UnderlyingObject", StringComparison.Ordinal) && !error.Message.Contains("reads SourceObject", StringComparison.Ordinal));
        }
        // The worker's own helpers are the production scope; this test binary is not, so nothing here may be allowed by accident. No walk
        // reads a link itself, each helper makes one read only, and Location.ReferencedAs has no reader.
        Check.Equal(true, CrossReferenceObjectReadersAllowed.All(a => a.Method.StartsWith("TiaMcp.Openness.V21.OpennessSession.", StringComparison.Ordinal)));
        foreach (var walk in new[] { "AddSources", "AddMemberSources", "XrefQuery", "AddAnalysisSources", "HmiCrossReferenceSources", "AddLibraryUpdateReferenceEdges" })
            Check.Equal(false, CrossReferenceObjectReadersAllowed.Any(a => a.Method.EndsWith("." + walk, StringComparison.Ordinal)));
        Check.Equal(2, CrossReferenceObjectReadersAllowed.Length);
        Check.Equal(CrossReferenceObjectReadersAllowed.Length, CrossReferenceObjectReadersAllowed.Select(a => a.Method).Distinct(StringComparer.Ordinal).Count());
        Check.Equal(false, CrossReferenceObjectReadersAllowed.Any(a => a.Read == "Location.get_ReferencedAs"));
    }

    private const string DriveNative = "TiaMcp.Tests.DriveOnlineFixtures+Native+";

    internal static Task DriveGuardAcceptsReviewedCallers()
    {
        var path = Assembly.GetExecutingAssembly().Location;
        VerifyDriveOnlineCalls(path, "TiaMcp.Tests.DriveOnlineFixtures+Reads", [DriveNative], []);
        // The allowed caller may copy RAM to ROM, also from a lambda the compiler moved into a display class.
        VerifyDriveOnlineCalls(path, "TiaMcp.Tests.DriveOnlineFixtures+Allowed", [DriveNative],
            [("TiaMcp.Tests.DriveOnlineFixtures+Allowed.Copy", "DriveDomainFunctions.PerformRAMtoROMCopyAllDriveObject")]);
        return Task.CompletedTask;
    }

    internal static async Task DriveGuardRejectsUnreviewedCalls()
    {
        var path = Assembly.GetExecutingAssembly().Location;
        (string, string)[] copyOnly = [("TiaMcp.Tests.DriveOnlineFixtures+Allowed.Copy", "DriveDomainFunctions.PerformRAMtoROMCopyAllDriveObject"),
            ("TiaMcp.Tests.DriveOnlineFixtures+FactoryReset.Copy", "DriveDomainFunctions.PerformRAMtoROMCopyAllDriveObject")];
        foreach (var (scope, allowed, text) in new (string, (string, string)[], string)[]
        {
            ("FactoryReset", copyOnly, "PerformFactoryReset, which the worker never calls"), ("Security", copyOnly, "OnlineDriveObject.get_Security, which the worker never calls"),
            ("OtherCopy", copyOnly, "PerformRAMtoROMCopyAllDriveObject outside its one reviewed caller"), ("Allowed", [], "PerformRAMtoROMCopyAllDriveObject outside its one reviewed caller"),
            ("Upload", copyOnly, "ParameterUploadProvider.ParameterUpload outside its one reviewed caller"),
        })
        {
            var error = await Check.ThrowsAsync<InvalidOperationException>(() =>
            {
                VerifyDriveOnlineCalls(path, "TiaMcp.Tests.DriveOnlineFixtures+" + scope, [DriveNative], allowed);
                return Task.CompletedTask;
            });
            Check.Equal(true, error.Message.Contains(text, StringComparison.Ordinal));
        }
        // Production: one worker method each, no factory reset or online security read anywhere.
        Check.Equal(true, DriveCallersAllowed.All(a => a.Method.StartsWith("TiaMcp.Openness.V21.OpennessSession.", StringComparison.Ordinal)));
        Check.Equal(2, DriveCallersAllowed.Length);
        Check.Equal(2, DriveCallersAllowed.Select(a => a.Call).Distinct(StringComparer.Ordinal).Count());
        Check.Equal(true, DriveCallsForbidden.Contains("DriveDomainFunctions.PerformFactoryReset") && DriveCallsForbidden.Contains("OnlineDriveObject.get_Security"));
    }

    private static void VerifyOwnedFixture(Type owner) => Verify(Assembly.GetExecutingAssembly().Location,
        typeof(SafetyFixtures.Safe).FullName!, typeof(SafetyFixtures.ProcessDescriptor).FullName!, false,
        owner.FullName!, typeof(SafetyFixtures.Portal).FullName!);

    private static void VerifyFixture(Type boundary) => Verify(Assembly.GetExecutingAssembly().Location,
        boundary.FullName!, typeof(SafetyFixtures.ProcessDescriptor).FullName!, inspectOutsideBoundary: false);

    private sealed class TypeNames(MetadataReader reader) : ISignatureTypeProvider<string, object?>
    {
        internal string Name(EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeDefinition => Definition((TypeDefinitionHandle)handle),
            HandleKind.TypeReference => Reference((TypeReferenceHandle)handle),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null),
            _ => "<" + handle.Kind + ">"
        };

        private string Definition(TypeDefinitionHandle handle)
        {
            var definition = reader.GetTypeDefinition(handle);
            var parent = definition.GetDeclaringType();
            return parent.IsNil ? Join(reader.GetString(definition.Namespace), reader.GetString(definition.Name))
                : Name(parent) + "+" + reader.GetString(definition.Name);
        }

        private string Reference(TypeReferenceHandle handle)
        {
            var reference = reader.GetTypeReference(handle);
            return reference.ResolutionScope.Kind == HandleKind.TypeReference
                ? Name(reference.ResolutionScope) + "+" + reader.GetString(reference.Name)
                : Join(reader.GetString(reference.Namespace), reader.GetString(reference.Name));
        }

        internal (string Description, string? MethodName) Describe(EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.MemberReference:
                    var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    var memberName = reader.GetString(member.Name);
                    if (member.GetKind() == MemberReferenceKind.Field)
                        return (Name(member.Parent) + "." + memberName + ":" + member.DecodeFieldSignature(this, null), null);
                    return (DescribeMethod(Name(member.Parent), memberName, member.DecodeMethodSignature(this, null)), memberName);
                case HandleKind.MethodDefinition:
                    var method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                    var methodName = reader.GetString(method.Name);
                    return (DescribeMethod(Name(method.GetDeclaringType()), methodName, method.DecodeSignature(this, null)), methodName);
                case HandleKind.MethodSpecification:
                    return Describe(reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method);
                default:
                    return (Name(handle), null);
            }
        }

        private static string DescribeMethod(string owner, string name, MethodSignature<string> signature) =>
            owner + "." + name + "(" + string.Join(",", signature.ParameterTypes) + "):" + signature.ReturnType;
        private static string Join(string space, string name) => space.Length == 0 ? name : space + "." + name;
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', Math.Max(shape.Rank - 1, 0)) + "]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => DescribeMethod("", "function", signature);
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte rawTypeKind) => Name(handle);
        public string GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte rawTypeKind) => Name(handle);
        public string GetTypeFromSpecification(MetadataReader metadata, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => Name(handle);
    }
}

// These synthetic classes are only read as IL by the guard's self-tests. They are never invoked.
// Their members stay instance members: the guard's checks look for instance calls (callvirt) on these shapes.
#pragma warning disable CA1822
internal static class SafetyFixtures
{
    internal sealed class GraphicList
    {
        public void Export() => throw new InvalidOperationException("Metadata-only export fixture must never execute.");
    }
    internal static Action RetainedUnsafeExporter(GraphicList list) => () => list.Export();

    internal sealed class Portal : IDisposable
    {
        public Portal() { }
        public static Portal Attach() => throw new InvalidOperationException("Synthetic attachment must never run.");
        public ProcessDescriptor GetCurrentProcess() => throw new InvalidOperationException("Metadata only.");
        public void Dispose() => throw new InvalidOperationException("Metadata only.");
    }

    internal sealed class OwnedPortal : IDisposable
    {
        private readonly Portal _connection;
        public OwnedPortal() { _connection = new Portal(); }
        public Portal Connection => _connection;
        public void Dispose() { var process = _connection.GetCurrentProcess(); _connection.Dispose(); process.Dispose(); }
    }

    internal sealed class InjectedPortal : IDisposable
    {
        private readonly Portal _connection;
        public InjectedPortal(Portal connection) { _connection = connection; }
        public void Dispose() { var process = _connection.GetCurrentProcess(); _connection.Dispose(); process.Dispose(); }
    }

    internal sealed class AttachedPortal : IDisposable
    {
        private readonly Portal _connection;
        public AttachedPortal() { _connection = Portal.Attach(); }
        public void Dispose() { var process = _connection.GetCurrentProcess(); _connection.Dispose(); process.Dispose(); }
    }

    internal sealed class MutablePortal : IDisposable
    {
        private Portal _connection;
        public MutablePortal() { _connection = new Portal(); }
        public void Dispose() { var process = _connection.GetCurrentProcess(); _connection.Dispose(); process.Dispose(); }
    }

    internal sealed class ProcessDescriptor : IDisposable
    {
        public int Id => 123;
        public void Dispose() => throw new InvalidOperationException("Synthetic destructive operation must never run.");
    }

    internal static class Safe
    {
        public static int Inspect() => new ProcessDescriptor().Id;
    }

    internal static class ExplicitDispose
    {
        public static void Inspect() => new ProcessDescriptor().Dispose();
    }

    internal static class UsingDispose
    {
        public static int Inspect()
        {
            using var process = new ProcessDescriptor();
            return process.Id;
        }
    }

    internal static class NestedDispose
    {
        private static class Helper
        {
            public static void Inspect() => ((IDisposable)new ProcessDescriptor()).Dispose();
        }
        public static void Inspect() => Helper.Inspect();
    }

    internal static class EscapingDescriptor
    {
        public static ProcessDescriptor Inspect() => new();
    }
}

// Read as IL by the cross-reference guard's self-tests only; never invoked. Native mirrors the Siemens cross-reference types.
internal static class CrossReferenceFixtures
{
    internal static class Native
    {
        internal sealed class SourceObject
        {
            public string Name => "S";
            public object? UnderlyingObject => throw new InvalidOperationException("Metadata only.");
        }
        internal sealed class ReferenceObject
        {
            public string Name => "R";
            public object? UnderlyingObject => throw new InvalidOperationException("Metadata only.");
        }
        internal sealed class Location
        {
            public string ReferencedAsName => "";
            public object? ReferencedAs => throw new InvalidOperationException("Metadata only.");
        }
    }

    internal static class TextOnly
    {
        public static string Walk(Native.SourceObject source, Native.ReferenceObject reference, Native.Location location) =>
            source.Name + reference.Name + location.ReferencedAsName;
    }

    internal static class SourceLink
    {
        public static bool Walk(Native.SourceObject source) => source.UnderlyingObject != null;
    }

    internal static class ReferenceLink
    {
        public static bool Walk(Native.ReferenceObject reference) => reference.UnderlyingObject != null;
    }

    internal static class ReferencedAs
    {
        public static bool Walk(Native.Location location) => location.ReferencedAs != null;
    }

    internal static class LambdaLink
    {
        public static Func<bool> Walk(Native.SourceObject source) => () => source.UnderlyingObject != null;
    }

    internal static class Allowed
    {
        public static Func<bool> Walk(Native.SourceObject source) => () => source.UnderlyingObject != null;
    }

    internal static class OtherRead
    {
        public static bool Walk(Native.SourceObject source, Native.ReferenceObject reference) => source.UnderlyingObject != null && reference.UnderlyingObject != null;
    }
}
internal static class DriveOnlineFixtures
{
    internal static class Native
    {
        internal sealed class DriveDomainFunctions
        {
            public bool PerformFactoryReset(int mode) => throw new InvalidOperationException("Metadata only: " + mode);
            public bool PerformRAMtoROMCopyAllDriveObject() => throw new InvalidOperationException("Metadata only.");
        }
        internal sealed class OnlineDriveObject
        {
            public int DriveObjectNumber => 1;
            public object? Security => throw new InvalidOperationException("Metadata only.");
        }
        internal sealed class ParameterUploadProvider
        {
            public object? ParameterUpload(object configuration) => throw new InvalidOperationException("Metadata only: " + configuration);
        }
    }

    internal static class Reads
    {
        public static int Read(Native.OnlineDriveObject driveObject) => driveObject.DriveObjectNumber;
    }

    internal static class Allowed
    {
        public static Func<bool> Copy(Native.DriveDomainFunctions functions) => () => functions.PerformRAMtoROMCopyAllDriveObject();
    }

    internal static class OtherCopy
    {
        public static bool Copy(Native.DriveDomainFunctions functions) => functions.PerformRAMtoROMCopyAllDriveObject();
    }

    internal static class FactoryReset
    {
        public static bool Copy(Native.DriveDomainFunctions functions) => functions.PerformRAMtoROMCopyAllDriveObject() && functions.PerformFactoryReset(0);
    }

    internal static class Security
    {
        public static bool Read(Native.OnlineDriveObject driveObject) => driveObject.Security != null;
    }

    internal static class Upload
    {
        public static object? Run(Native.ParameterUploadProvider provider) => provider.ParameterUpload(new object());
    }
}
#pragma warning restore CA1822
