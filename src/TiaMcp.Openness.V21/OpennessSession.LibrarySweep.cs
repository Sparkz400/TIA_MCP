using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.Types;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    // #365 library_compare_sweep: the worker half of one sweep step. The Host loops over the inputs and calls
    // library_compare_sweep_input once per file; each call opens that one file read-only in the owned Portal (a project as
    // a secondary project, a library from an owned working copy), runs the same native CompareToLibrary as library_compare
    // against the registered reference, reads the library metadata the Host turns into type, dependency and master-copy
    // rows, and closes it again. Nothing is saved, compiled, upgraded or changed; an input already open in this Portal is
    // read in place and left open.
    internal sealed partial class OpennessSession
    {
        internal const int SweepMaxRows = 50000;

        private void RequireSweepOwnedPortal()
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "library_compare_sweep opens input files only in a worker-owned TIA instance; an attached user TIA is never used to open other projects or libraries.",
                new JObject { ["remediation"] = "tia_detach, tia_start, open the reference with library_open, then repeat the sweep." });
        }

        private static int SweepRowBudget(JObject args)
        {
            int max = args.Value<int?>("maxRows") ?? 10000;
            if (max < 1 || max > SweepMaxRows) throw new BridgeException("InvalidRequest", "maxRows must be 1.." + SweepMaxRows + ".");
            return max;
        }

        private JObject LibrarySweepReference(JObject args)
        {
            RequireSweepOwnedPortal();
            var reference = ResolveLibrary(ChangeText(args, "libraryId", 64));
            var result = Envelope();
            result["reference"] = new JObject
            {
                ["libraryId"] = reference.Id, ["kind"] = reference.Project != null ? "project" : reference.Global.GetType().Name,
                ["name"] = reference.Project?.Name ?? reference.Global.Name, ["path"] = reference.Project?.Path?.FullName ?? reference.Global.Path?.FullName,
                ["originalSourcePath"] = reference.OriginalSourcePath, ["sourceSha256"] = reference.SourceHash,
                ["libraryVersion"] = reference.Global?.Version,
            };
            result["facts"] = LibrarySweepFacts(reference.Native, args.Value<bool?>("includeMasterCopyDescriptions") != false, SweepRowBudget(args));
            return result;
        }

        private JObject LibrarySweepInput(JObject args)
        {
            RequireSweepOwnedPortal();
            var reference = ResolveLibrary(ChangeText(args, "referenceLibraryId", 64));
            string path = ChangeText(args, "path", 4096);
            if (!ProjectPathIsAbsolute(path)) throw new BridgeException("InvalidRequest", "An absolute input path on the TIA host is required.");
            path = Path.GetFullPath(path);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".ap21" && extension != ".al21" && extension != ".zal21")
                throw new BridgeException("UnsupportedInput", "The sweep opens V21 projects (.ap21) and global libraries (.al21, .zal21) only.");
            if (!File.Exists(path)) throw new BridgeException("InputNotFound", "The input file does not exist on the TIA host.");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new BridgeException("UnsupportedInput", "A linked input file is not opened.");
            int max = SweepRowBudget(args);
            bool masters = args.Value<bool?>("includeMasterCopyDescriptions") != false;
            var result = Envelope();
            result["path"] = path; result["saved"] = false; result["compiled"] = false; result["upgraded"] = false;
            if (extension == ".ap21") SweepProject(reference, path, ArtifactDirectory(args), result, max, masters);
            else SweepLibrary(reference, path, extension == ".zal21", ArtifactDirectory(args), result, max, masters);
            return result;
        }

        private void SweepProject(ManagedLibrary reference, string path, string artifactDirectory, JObject result, int max, bool masters)
        {
            result["kind"] = "project";
            var open = _portal.Projects.FirstOrDefault(p => string.Equals(p.Path?.FullName, path, StringComparison.OrdinalIgnoreCase));
            result["alreadyOpen"] = open != null;
            Project project = open;
            string root = null;
            if (project == null)
            {
                // V21 refuses CompareToLibrary in a secondary (read-only) project in both directions ("The operation is not
                // permitted in a read-only context", observed natively on 9 December 2026). The original is therefore never
                // opened: its saved folder is copied into an owned working copy, which is opened as the primary project,
                // compared, closed without saving and deleted, as project_open_copy does for a read-only source.
                var primary = _portal.Projects.FirstOrDefault(p => p.IsPrimary);
                if (primary != null)
                    throw new BridgeException("PrimaryProjectOpen", "A project input is compared from an owned working copy opened as the primary project, and this Portal already has a primary project open (" + primary.Name + "). Sweep in an empty owned instance, or close that project first.",
                        new JObject { ["opened"] = false, ["closed"] = false, ["primaryProject"] = primary.Path?.FullName });
                System.Collections.Generic.IReadOnlyList<ProjectLockRules.PortalView> holders;
                try { holders = ProjectLockRules.Holders(path, VisiblePortals(), _processId); }
                catch (Exception) { holders = new ProjectLockRules.PortalView[0]; }
                if (holders.Count > 0)
                    throw new BridgeException("ProjectLocked", "Another TIA Portal (process " + string.Join(", ", holders.Select(h => h.ProcessId)) + ") has the project open; its saved folder may not be consistent, so it was not copied or opened.",
                        new JObject { ["opened"] = false, ["closed"] = false, ["lockHolders"] = new JArray(holders.Select(h => h.ProcessId)) });
                var file = new FileInfo(path);
                root = Path.Combine(artifactDirectory, "w_" + Guid.NewGuid().ToString("N").Substring(0, 12));
                string copyPath = Path.Combine(root, file.Directory.Name, file.Name);
                // No login is ever answered: TIA calls the delegate only for a UMAC-protected project, which becomes this input's failure.
                var prompt = new UmacPrompt(null, null, null);
                try
                {
                    Directory.CreateDirectory(root);
                    result["copiedFiles"] = CopyProjectFolder(file.Directory, new DirectoryInfo(Path.Combine(root, file.Directory.Name)));
                    foreach (string copied in Directory.GetFiles(Path.Combine(root, file.Directory.Name), "*", SearchOption.AllDirectories))
                        File.SetAttributes(copied, File.GetAttributes(copied) & ~FileAttributes.ReadOnly);
                    project = _portal.Projects.Open(new FileInfo(copyPath), prompt.Answer, ProjectOpenMode.Primary);
                }
                catch (Exception error)
                {
                    TryDeleteSweepCopy(root, result);
                    var details = new JObject { ["opened"] = false, ["closed"] = false, ["nativeMessage"] = error.Message, ["nativeType"] = error.GetType().FullName };
                    if (error is BridgeException bridge) throw new BridgeException(bridge.Code, bridge.Message, details);
                    if (prompt.Requests > 0) throw new BridgeException("UmacCredentialRequired", "The project is UMAC-protected; the sweep answers no login and compared nothing. Open it with project_open and a stored login, then compare with library_compare.", details);
                    throw new BridgeException("InputOpenFailed", "TIA could not open a working copy of the project: " + error.Message, details);
                }
                result["opened"] = true;
                result["openedFrom"] = "ownedWorkingCopy";
            }
            else result["opened"] = false;
            Exception failure = null;
            try
            {
                // The source is only read; a project already open in this Portal is compared as it is (a secondary one is refused by TIA).
                result["readOnly"] = open == null || !open.IsPrimary;
                result["projectName"] = project.Name; result["projectVersion"] = project.Version;
                result["libraryName"] = project.Name + " project library";
                result["modifiedInMemoryBefore"] = project.IsModified;
                SweepCompare(reference, project.ProjectLibrary, result, max, masters);
                result["modifiedInMemoryAfter"] = project.IsModified;
            }
            catch (Exception error) { failure = error; }
            result["closed"] = false;
            if (open == null)
            {
                try { project.Close(); result["closed"] = true; }
                catch (Exception error) { result["closeFailure"] = error.Message; }
                if (result.Value<bool>("closed")) TryDeleteSweepCopy(root, result);
            }
            if (failure != null) throw SweepFailure(failure, result);
        }
        private void SweepLibrary(ManagedLibrary reference, string path, bool archive, string artifactDirectory, JObject result, int max, bool masters)
        {
            result["kind"] = archive ? "globalLibraryArchive" : "globalLibrary";
            var open = _portal.GlobalLibraries.FirstOrDefault(l => string.Equals(l.Path?.FullName, path, StringComparison.OrdinalIgnoreCase));
            result["alreadyOpen"] = open != null;
            GlobalLibrary library = open;
            string root = null;
            if (library == null)
            {
                // The original is never opened: TIA opens an owned working copy (a directory copy, or the archive retrieved
                // from an owned snapshot), as library_open does, and the copy is deleted after closing.
                root = Path.Combine(artifactDirectory, "w_" + Guid.NewGuid().ToString("N").Substring(0, 12));
                string work = Path.Combine(root, "work"), snapshot = Path.Combine(root, "source");
                Directory.CreateDirectory(work); Directory.CreateDirectory(snapshot);
                try
                {
                    if (archive)
                    {
                        if (new FileInfo(path).Length > 1024L * 1024 * 1024) throw new BridgeException("PackageLimitExceeded", "A native library archive exceeds the 1 GiB snapshot limit.");
                        string copy = Path.Combine(snapshot, Path.GetFileName(path));
                        LibraryCopyArchiveSnapshot(path, copy);
                        result["sourceSha256"] = ChangeFileHash(copy);
                        library = _portal.GlobalLibraries.Retrieve(new FileInfo(copy), new DirectoryInfo(work), OpenMode.ReadOnly);
                    }
                    else
                    {
                        string sourceDirectory = Path.GetDirectoryName(path);
                        string sourceHash = LibraryDirectoryHash(sourceDirectory);
                        LibraryCopyWorkingDirectory(sourceDirectory, work);
                        if (LibraryDirectoryHash(work) != sourceHash) throw new BridgeException("PackageChanged", "The library directory changed while the working copy was being made.");
                        result["sourceSha256"] = sourceHash;
                        library = _portal.GlobalLibraries.Open(new FileInfo(Path.Combine(work, Path.GetFileName(path))), OpenMode.ReadOnly);
                    }
                }
                catch (Exception error)
                {
                    TryDeleteSweepCopy(root, result);
                    var details = new JObject { ["opened"] = false, ["closed"] = false, ["nativeMessage"] = error.Message, ["nativeType"] = error.GetType().FullName };
                    if (error is BridgeException bridge) throw new BridgeException(bridge.Code, bridge.Message, details);
                    throw new BridgeException("InputOpenFailed", "TIA could not open the library read-only: " + error.Message, details);
                }
                result["opened"] = true;
                result["openedFrom"] = archive ? "ownedArchiveRetrieval" : "ownedWorkingCopy";
            }
            else result["opened"] = false;
            Exception failure = null;
            try
            {
                result["readOnly"] = true;
                result["libraryName"] = library.Name; result["libraryVersion"] = library.Version;
                result["modifiedInMemoryBefore"] = library.IsModified;
                SweepCompare(reference, library, result, max, masters);
                result["modifiedInMemoryAfter"] = library.IsModified;
            }
            catch (Exception error) { failure = error; }
            result["closed"] = false;
            if (open == null)
            {
                try { (library as UserGlobalLibrary)?.Close(); result["closed"] = library is UserGlobalLibrary; }
                catch (Exception error) { result["closeFailure"] = error.Message; }
                if (result.Value<bool>("closed")) TryDeleteSweepCopy(root, result);
            }
            if (failure != null) throw SweepFailure(failure, result);
        }

        private static void TryDeleteSweepCopy(string root, JObject result)
        {
            try { if (root != null && Directory.Exists(root)) Directory.Delete(root, true); result["workingCopyDeleted"] = true; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { result["workingCopyDeleted"] = false; result["workingCopy"] = root; }
        }

        // A failure after the open keeps whether the input was opened and closed again, so the Host can report it per input.
        private static BridgeException SweepFailure(Exception error, JObject result)
        {
            var details = new JObject();
            foreach (string key in new[] { "kind", "alreadyOpen", "opened", "closed", "closeFailure", "openedFrom", "projectName", "projectVersion", "libraryName", "libraryVersion", "workingCopyDeleted" })
                if (result[key] != null) details[key] = result[key].DeepClone();
            if (error is BridgeException bridge)
            {
                if (bridge.Details != null) foreach (var property in bridge.Details.Properties()) if (details[property.Name] == null) details[property.Name] = property.Value.DeepClone();
                return new BridgeException(bridge.Code, bridge.Message, details);
            }
            details["nativeMessage"] = error.Message; details["nativeType"] = error.GetType().FullName;
            return new BridgeException("InputCompareFailed", "The native comparison of this input failed: " + error.Message, details);
        }

        private static void SweepCompare(ManagedLibrary reference, ILibrary input, JObject result, int max, bool masters)
        {
            var rows = new JArray(); var budget = new ScanBudget(max);
            FlattenLibraryComparison(NativeLibraryComparison(reference, input).RootElement, rows, budget, 0);
            result["compare"] = new JObject { ["left"] = "reference", ["right"] = "input", ["items"] = rows, ["truncated"] = budget.Truncated, ["maxRows"] = max };
            result["facts"] = LibrarySweepFacts(input, masters, max);
        }
        /// <summary>Type, version, dependency and master-copy metadata of one library within one entry budget. Dependencies are the
        /// exact versions each version requires (LibraryTypeVersion.Dependencies); defaults are IsDefault. A type TIA cannot load stays an unavailable row.</summary>
        private static JObject LibrarySweepFacts(ILibrary library, bool masters, int max)
        {
            var budget = new ScanBudget(max);
            var types = new JArray();
            foreach (var item in WalkLibraryTypes(library.TypeFolder, "/types", budget, 0))
            {
                var type = item.Value;
                try
                {
                    var versions = new JArray();
                    foreach (var version in type.Versions)
                    {
                        if (!budget.Take()) break;
                        var dependencies = new JArray();
                        foreach (var dependency in version.Dependencies)
                        {
                            if (!budget.Take()) break;
                            dependencies.Add(new JObject { ["typeGuid"] = dependency.TypeObject.Guid.ToString("D"), ["typeName"] = dependency.TypeObject.Name, ["versionGuid"] = dependency.Guid.ToString("D"), ["version"] = dependency.VersionNumber.ToString() });
                        }
                        versions.Add(new JObject { ["versionGuid"] = version.Guid.ToString("D"), ["version"] = version.VersionNumber.ToString(), ["state"] = version.State.ToString(), ["isDefault"] = version.IsDefault, ["dependencies"] = dependencies });
                    }
                    types.Add(new JObject { ["path"] = item.Key, ["name"] = type.Name, ["typeGuid"] = type.Guid.ToString("D"), ["status"] = type.Status.ToString(), ["engineeringType"] = type.GetType().Name, ["versions"] = versions });
                }
                catch (Exception error) when (!(error is BridgeException))
                {
                    string name; try { name = type.Name; } catch (Exception) { name = null; }
                    types.Add(new JObject { ["path"] = item.Key, ["name"] = name, ["unavailable"] = true, ["reason"] = error.Message });
                }
            }
            var copies = new JArray();
            if (masters)
                foreach (var item in WalkLibraryMasters(library.MasterCopyFolder, "/masterCopies", budget, 0))
                {
                    try
                    {
                        var contents = new JArray(item.Value.ContentDescriptions.Take(201).Select(x => new JObject { ["name"] = x.ContentName, ["type"] = x.ContentType?.ToString() }));
                        copies.Add(new JObject { ["path"] = item.Key, ["name"] = item.Value.Name, ["author"] = item.Value.Author, ["creationDate"] = item.Value.CreationDate.ToUniversalTime().ToString("O"), ["contents"] = contents, ["contentsTruncated"] = contents.Count > 200 });
                        if (contents.Count > 200) contents.RemoveAt(200);
                    }
                    catch (Exception error) when (!(error is BridgeException))
                    {
                        copies.Add(new JObject { ["path"] = item.Key, ["unavailable"] = true, ["reason"] = error.Message });
                    }
                }
            return new JObject { ["types"] = types, ["masterCopies"] = copies, ["masterCopiesRead"] = masters, ["truncated"] = budget.Truncated, ["entriesRead"] = budget.Used, ["maxEntries"] = max };
        }
    }
}
