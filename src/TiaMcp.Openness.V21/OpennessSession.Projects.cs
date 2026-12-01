using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        private JObject ProjectRetrieve(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal || _portal.Projects.Count != 0)
                throw new BridgeException("ProjectIsolationRequired", "Archive retrieval requires an empty worker-owned TIA instance.");
            string path = args.Value<string>("archivePath");
            string expected = args.Value<string>("expectedSha256");
            if (!ProjectPathIsAbsolute(path) || !string.Equals(Path.GetExtension(path), ".zap21", StringComparison.OrdinalIgnoreCase) ||
                expected == null || !Regex.IsMatch(expected, "^[0-9a-fA-F]{64}$"))
                throw new BridgeException("InvalidRequest", "An absolute .zap21 archive path and its 64-character SHA-256 are required.");
            var file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists) throw new BridgeException("ArchiveNotFound", "The selected archive does not exist.");
            var artifact = FileArtifact(file);
            artifact["mediaType"] = "application/octet-stream";
            if (!string.Equals(expected, artifact.Value<string>("sha256"), StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("CheckpointInvalid", "The archive content does not match the expected hash.");
            string directory = SharedMutationPlannedDestination("projectRetrieve", () => Path.Combine(ArtifactDirectory(args), "r_" + Guid.NewGuid().ToString("N").Substring(0, 12)));
            // Reserve space for a native project name. An archive may still have a longer
            // name; native retrieval fails without modifying an existing open project.
            if (directory.Length > 80) throw new BridgeException("RecoveryPathTooLong", "Use a shorter artifact directory for TIA's project path limit.");
            // A UMAC login arrives only as the Host's sealed envelope for this admitted lease, bound to this exact archive.
            var login = RoutedCredentials.ParseUmacRequest(args["umac"]);
            if (login != null && login.Reference == null) AdmittedUmacSlots("project_retrieve", args);
            SecureString password = login == null ? null : OpenAdmittedUmac("project_retrieve", file.FullName, login);
            var prompt = new UmacPrompt(login?.UserName, login?.UserType, password);
            Directory.CreateDirectory(directory);
            var result = Envelope();
            result["archive"] = artifact;
            result["destination"] = directory;
            try
            {
                var project = _portal.Projects.Retrieve(file, new DirectoryInfo(directory), prompt.Answer);
                _retrievedProjectPaths.Add(project.Path.FullName);
                result["project"] = ProjectInfo(project);
                result["retrieved"] = true;
                if (prompt.Requests > 0) RecordUmacLogin(project.Path.FullName, prompt);
                if (login != null) result["umac"] = UmacRetrievedReport(prompt, project.Path.FullName);
                else if (prompt.Requests > 0) result["umac"] = new JObject { ["loginRequested"] = true, ["answered"] = false };
                return result;
            }
            catch (Exception exception)
            {
                result["retrieved"] = false;
                result["failure"] = exception.Message;
                if (prompt.Requests > 0)
                {
                    // Without a callback TIA was seen extracting the archive before refusing the open; any folder it left is reported.
                    if (ExtractedProject(directory) is string extracted) result["extractedProjectPath"] = extracted;
                    throw prompt.Refusal(exception, "project_retrieve", file.FullName, result,
                        "TIA did not open the retrieved project: it is UMAC-protected. ");
                }
                throw new BridgeException("ArchiveRetrieveFailed", exception.Message, result);
            }
            finally { password?.Dispose(); }
        }

        // The one .ap21 TIA extracted into a retrieve destination (directly or one folder down), or null.
        private static string ExtractedProject(string directory)
        {
            try
            {
                var found = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.ap21", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.GetDirectories(directory).SelectMany(sub => Directory.GetFiles(sub, "*.ap21", SearchOption.TopDirectoryOnly))).Take(2).ToArray() : new string[0];
                return found.Length == 1 ? Path.GetFullPath(found[0]) : null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
        }

        // Projects this session opened or retrieved with a UMAC login, by path: a later project_copy of one needs the login again.
        private readonly Dictionary<string, (string UserName, string UserType)> _umacLogins = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        private void RecordUmacLogin(string projectPath, UmacPrompt prompt)
        {
            if (prompt.UserName != null) _umacLogins[projectPath] = (prompt.UserName, prompt.UserType);
        }

        // A retrieved or copied UMAC project lives at a new path; project_open of it later needs a credential bound to that path.
        private static JObject UmacRetrievedReport(UmacPrompt prompt, string projectPath) => new JObject
        {
            ["userName"] = prompt.UserName, ["userType"] = prompt.UserType, ["loginRequested"] = prompt.Requests > 0, ["loginRequests"] = prompt.Requests,
            ["reopen"] = new JObject
            {
                ["tool"] = "project_open", ["path"] = projectPath, ["expectedBinding"] = RoutedCredentials.UmacBinding(projectPath, prompt.UserName, prompt.UserType),
                ["note"] = "To open this copy again later with project_open, store the password under this binding with the local credential CLI (TiaMcp.Host.exe --credential-store create --binding <file>) and pass that reference. Never send the password in chat.",
            },
        };

        // Answers TIA's UMAC login request for one open or retrieve. With a login it answers once: a refused password is never
        // resent, so a wrong one cannot loop or lock the account. Without one it leaves the first request unanswered and only
        // records that the project is protected; the typed refusal is raised once the native call returns, because a worker
        // exception thrown from a TIA callback left the Portal disposed (PlcMasterSecretPassword, natively, 26 November 2026).
        // No empty or guessed login reaches TIA. TIA calls it only for a protected project (ProjectComposition.Open/Retrieve, umacDelegate).
        private sealed class UmacPrompt
        {
            internal readonly string UserName, UserType;
            private readonly SecureString _password;
            internal int Requests;

            internal UmacPrompt(string userName, string userType, SecureString password) { UserName = userName; UserType = userType; _password = password; }

            internal void Answer(UmacCredentials credentials)
            {
                Requests++;
                if (_password == null)
                {
                    // Bound only: a second request for an unanswered login would otherwise repeat without end.
                    if (Requests > 1) throw new BridgeException("UmacCredentialRequired", "TIA asked again for the UMAC project login that was left unanswered; nothing was sent to TIA.");
                    return;
                }
                if (Requests > 1)
                    throw new BridgeException("UmacLoginRejected", "TIA asked for the project login again, so the stored password for " + UserName + " was not accepted. It was not retried.");
                credentials.Type = UserType == "global" ? UmacUserType.Global : UmacUserType.Project;
                credentials.Name = UserName;
                credentials.SetPassword(_password);
            }

            // The refusal of a call during which TIA asked for the login, whatever exception TIA wrapped the answer in: without a
            // login the exact public binding to store, with one UmacLoginFailed or UmacLoginRejected.
            internal BridgeException Refusal(Exception error, string tool, string boundPath, JObject details, string prefix)
            {
                details["nativeMessage"] = error.Message;
                if (_password == null)
                {
                    details.Merge(RoutedCredentials.UmacRoute(tool, boundPath, null, null));
                    return new BridgeException("UmacCredentialRequired", prefix + "No UMAC credential was given. Ask the user for the UMAC user name and type (never the password) and call " + tool +
                        " again with umacUserName and umacUserType: the refusal then names the exact binding to store with the local credential CLI.", details);
                }
                details["umac"] = new JObject { ["userName"] = UserName, ["userType"] = UserType, ["loginRequested"] = true, ["loginRequests"] = Requests };
                details["remediation"] = "Check the user name, user type and stored password against the project's UMAC users. TIA V21 words a wrong password as a deactivated account; the password was sent once and not retried, and a later call with the right password still succeeds.";
                string message = prefix + "TIA did not accept the stored login for " + UserName + ": " + error.Message;
                if (Requests > 1) return new BridgeException("UmacLoginRejected", message, details);
                return new BridgeException("UmacLoginFailed", message, details);
            }
        }

        private JObject ProjectOpen(JObject args)
        {
            if (_portal == null) throw new BridgeException("NotAttached", "project_open needs a worker-owned TIA instance.",
                new JObject { ["remediation"] = "Call tia_start, then project_open." });
            if (!_ownsPortal || _portal.Projects.Count != 0)
                throw new BridgeException("ProjectIsolationRequired", "project_open requires an empty worker-owned instance started with tia_start.",
                    new JObject { ["ownsPortal"] = _ownsPortal, ["openProjects"] = new JArray(_portal.Projects.Select(p => p.Path?.FullName ?? p.Name)),
                        ["remediation"] = _ownsPortal ? "Close the open project with project_close (or tia_detach and tia_start), then project_open."
                            : "This session is attached to a user-owned TIA. tia_detach, then tia_start for an owned instance." });
            string path = args.Value<string>("path");
            if (!ProjectPathIsAbsolute(path) || !string.Equals(Path.GetExtension(path), ".ap21", StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("InvalidRequest", "An absolute existing .ap21 project path on the TIA host is required. Automatic upgrades are not performed; use project_upgrade for V14-V20 projects.");
            var file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists) throw new BridgeException("ProjectNotFound", "The .ap21 project file does not exist on this host.");
            bool readOnly = args.Value<bool?>("readOnly") == true;
            // A UMAC login arrives only as the Host's sealed envelope (CredentialRoute); it opens for this exact path and user.
            var login = RoutedCredentials.ParseUmac(args["umac"]);
            Project project;
            SecureString password = login == null ? null : RoutedCredentials.OpenUmac(login, file.FullName);
            // Always a delegate: without a login it only detects a protected project (TIA calls it for no other), so the
            // refusal names the exact binding to store instead of TIA's localized message.
            var prompt = new UmacPrompt(login?.UserName, login?.UserType, password);
            try { project = readOnly ? _portal.Projects.Open(file, prompt.Answer, ProjectOpenMode.Secondary) : _portal.Projects.Open(file, prompt.Answer); }
            catch (Exception error)
            {
                // TIA decides whether the open is possible; when it fails, name any other Portal that has the project open,
                // since the native exception does not. Without such a Portal the native failure is reported unchanged.
                IReadOnlyList<ProjectLockRules.PortalView> holders;
                try { holders = ProjectLockRules.Holders(file.FullName, VisiblePortals(), _processId); }
                catch (Exception) { if (prompt.Requests > 0) throw prompt.Refusal(error, "project_open", file.FullName, new JObject(), ""); throw error; }
                if (holders.Count == 0)
                {
                    // TIA never asked for the login: the failure is not about it and is reported unchanged.
                    if (prompt.Requests == 0) throw;
                    var refusal = prompt.Refusal(error, "project_open", file.FullName, new JObject(), "");
                    if (login != null) refusal = new BridgeException(refusal.Code, "TIA did not open the project with the stored login for " + login.UserName + ": " + error.Message, refusal.Details);
                    throw refusal;
                }
                var details = ProjectLockRules.Refusal(file.FullName, holders);
                details["nativeMessage"] = error.Message;
                throw new BridgeException("ProjectLocked", "TIA could not open the project, and another TIA Portal (process " + string.Join(", ", holders.Select(h => h.ProcessId))
                    + ") has it open: " + error.Message, details);
            }
            finally { password?.Dispose(); }
            if (prompt.Requests > 0) RecordUmacLogin(project.Path.FullName, prompt);
            else _umacLogins.Remove(project.Path.FullName);
            // Mutation refusal keys on the native IsPrimary state, so a read-only request must read back as secondary.
            if (readOnly && project.IsPrimary)
            {
                project.Close();
                throw new BridgeException("ReadOnlyOpenUnverified", "TIA opened the project as primary; it was closed again without saving.");
            }
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["opened"] = true;
            result["readOnly"] = !project.IsPrimary;
            result["saved"] = false;
            if (login != null) result["umac"] = UmacReport(login, prompt.Requests);
            else if (prompt.Requests > 0) result["umac"] = new JObject { ["loginRequested"] = true, ["answered"] = false };
            return result;
        }

        // Public facts of a UMAC login: who, which stored credential, and whether TIA asked for it (an unprotected project does not).
        private static JObject UmacReport(RoutedCredentials.UmacLogin login, int callbacks) => new JObject
        {
            ["userName"] = login.UserName, ["userType"] = login.UserType, ["credentialId"] = login.CredentialId,
            ["loginRequested"] = callbacks > 0, ["loginRequests"] = callbacks,
        };

        // Close one project in a worker-owned instance so another can be opened without restarting the Portal. A user-owned
        // TIA is never touched. Unsaved edits are refused unless discardUnsaved is set; nothing is ever saved here.
        private JObject ProjectClose(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "project_close closes projects only in a worker-owned instance started with tia_start; a user-owned TIA is never changed.");
            var project = SelectProject(args);
            bool discard = args.Value<bool?>("discardUnsaved") == true;
            bool modified = project.IsModified;
            if (modified && !discard) throw new BridgeException("UnsavedProject", "The project has unsaved edits. Save them through a change, or pass discardUnsaved:true to close without saving.",
                new JObject { ["project"] = ProjectInfo(project) });
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            project.Close();
            result["closed"] = true; result["saved"] = false; result["unsavedEditsDiscarded"] = modified;
            result["openProjects"] = new JArray(_portal.Projects.Select(p => p.Path?.FullName ?? p.Name));
            return result;
        }

        // Save one open project of a worker-owned instance. Edits made outside a change (simulation_download compiles in
        // memory, a scratch project created by the worker) otherwise had no save route but a compile-only change. A user-owned
        // TIA is never saved here; an unresolved change on the project refuses, because saving would persist its partial edits
        // and make its recovery archive the only way back.
        private JObject ProjectSave(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "project_save saves projects only in a worker-owned instance started with tia_start; save a user-owned project through a change (checkpointSave) or in TIA.");
            var project = SelectProject(args);
            if (!project.IsPrimary) throw new BridgeException("ReadOnlyProject", "The project is open read-only (secondary) and cannot be saved. Use project_open_copy for a writable copy.",
                new JObject { ["project"] = ProjectInfo(project) });
            RequireNoUnresolvedChange(project, null);
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            bool modified = project.IsModified;
            result["modifiedBefore"] = modified;
            if (modified)
            {
                _projectContent.Clear();
                InvalidateHmiObservations();
                result["unsavedEdits"] = AssessUnsavedEdits(project, "save");
                project.Save();
                RecordToolLeftSaveState(project, "project_save");
            }
            result["saved"] = modified;
            result["isModifiedAfter"] = project.IsModified;
            result["note"] = modified ? "The in-memory edits are now the saved state; no recovery archive was taken. Use change_prepare/change_apply when the edit itself needs a checkpoint."
                : "The project had no unsaved edits; nothing was written.";
            return result;
        }

        // Replace the one open project of a worker-owned instance by a read-write copy of its saved state. A primary project
        // is archived, closed and retrieved; a read-only (secondary) one, which V21 cannot archive, is closed and its saved
        // folder copied. Unsaved edits are refused; the copy is left open as the primary project. The original files are never written; work that needs a writable project
        // (block exports, snapshot capture) then runs on the copy instead of the real project.
        private JObject ProjectOpenCopy(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "project_open_copy requires a worker-owned instance started with tia_start.");
            if (_portal.Projects.Count != 1) throw new BridgeException("ProjectIsolationRequired", "project_open_copy needs exactly one open project in this instance.",
                new JObject { ["openProjects"] = new JArray(_portal.Projects.Select(p => p.Path?.FullName ?? p.Name)) });
            var source = SelectProject(args);
            if (source.IsModified) throw new BridgeException("UnsavedProject", "The open project has unsaved edits; the copy holds only the saved state. Save or discard them first.");
            // The copy would need the UMAC login again, which this tool does not take; refuse before the source is closed.
            if (_umacLogins.ContainsKey(source.Path.FullName)) throw UmacOpenCopyUnsupported(source.Path.FullName, false);
            string root = ArtifactDirectory(args);
            string archive = Path.Combine(root, EngineeringPaths.NewRecoveryArchiveName(root));
            string directory = EngineeringPaths.NewRecoveryDirectory(root, source.Name);
            if (File.Exists(archive) || Directory.Exists(directory)) throw new BridgeException("ArtifactExists", "The planned copy destination already exists.");
            var result = Envelope();
            string sourceName = source.Name;
            result["source"] = ProjectInfo(source);
            bool readOnlySource = !source.IsPrimary;
            result["sourceReadOnly"] = readOnlySource;
            Project copy;
            string sourcePath = source.Path.FullName;
            // No login is sent; a request for one only names the protected copy instead of TIA's localized failure.
            var prompt = new UmacPrompt(null, null, null);
            try
            {
                if (!readOnlySource)
                {
                    result["copyRoute"] = "archiveAndRetrieve";
                    source.Archive(new DirectoryInfo(Path.GetDirectoryName(archive)), Path.GetFileName(archive), ProjectArchivationMode.Compressed);
                    if (!File.Exists(archive)) throw new BridgeException("ArchiveFailed", "TIA did not produce the copy archive; the original stays open.", result);
                    result["archive"] = FileArtifact(new FileInfo(archive), "application/octet-stream");
                    source.Close();
                    result["sourceClosed"] = true;
                    Directory.CreateDirectory(directory);
                    copy = _portal.Projects.Retrieve(new FileInfo(archive), new DirectoryInfo(directory), prompt.Answer, ProjectOpenMode.Primary);
                }
                else
                {
                    // V21 refuses Project.Archive on a secondary project ("not permitted in a read-only context", observed natively
                    // on 14 November 2026). A secondary project has nothing to save, so close it and copy its saved folder instead;
                    // the copy is opened as the primary project. The original folder is only read.
                    result["copyRoute"] = "closeAndCopyFolder";
                    var file = new FileInfo(sourcePath);
                    source.Close();
                    result["sourceClosed"] = true;
                    var copied = CopyProjectFolder(file.Directory, new DirectoryInfo(Path.Combine(directory, file.Directory.Name)));
                    result["copiedFiles"] = copied;
                    copy = _portal.Projects.Open(new FileInfo(Path.Combine(directory, file.Directory.Name, file.Name)), prompt.Answer);
                }
            }
            catch (Exception) when (prompt.Requests > 0) { throw UmacOpenCopyUnsupported(sourcePath, true); }
            if (copy.Name != sourceName || !copy.Path.FullName.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("CopyVerificationFailed", "The copy is not the source project inside its new directory.", result);
            result["project"] = ProjectInfo(copy);
            result["readOnly"] = !copy.IsPrimary;
            result["temporaryCopy"] = true;
            result["note"] = "The open project is now the copy; the original is closed and unchanged. Changes apply to the copy only.";
            return result;
        }

        private static BridgeException UmacOpenCopyUnsupported(string sourcePath, bool sourceClosed) => new BridgeException("UmacOpenCopyUnsupported",
            (sourceClosed ? "TIA asked for a UMAC login to open the copy, and project_open_copy takes none; the source was closed unchanged and nothing is open now. "
                : "This project was opened with a UMAC login, and project_open_copy takes none; nothing was archived or closed. ") +
            "Use project_copy with umacUserName, umacUserType and the umacCredential project_open used, then project_open of the copy.",
            new JObject { ["sourcePath"] = sourcePath, ["sourceClosed"] = sourceClosed, ["alternative"] = "project_copy" });

        // Copies a closed project's folder file by file; links and junctions are refused so nothing outside the folder is read.
        private static int CopyProjectFolder(DirectoryInfo source, DirectoryInfo destination)
        {
            if (destination.Exists) throw new BridgeException("ArtifactExists", "The planned copy destination already exists.");
            if ((source.Attributes & FileAttributes.ReparsePoint) != 0) throw new BridgeException("UnsupportedProjectFolder", "The project folder is a link or junction; it is not copied.");
            int count = 0;
            destination.Create();
            foreach (var directory in source.GetDirectories())
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new BridgeException("UnsupportedProjectFolder", "The project folder contains a link or junction; it is not copied.");
                count += CopyProjectFolder(directory, new DirectoryInfo(Path.Combine(destination.FullName, directory.Name)));
            }
            foreach (var file in source.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new BridgeException("UnsupportedProjectFolder", "The project folder contains a linked file; it is not copied.");
                file.CopyTo(Path.Combine(destination.FullName, file.Name), false);
                count++;
            }
            return count;
        }

        // Write the saved state of an open project to a new .zap21 archive under the artifacts directory. The project is
        // never saved, closed or changed; unsaved edits are refused because Archive would not contain them.
        private JObject ProjectArchive(JObject args)
        {
            EnsureAttached();
            var project = SelectProject(args);
            if (project.IsModified) throw new BridgeException("UnsavedProject", "project_archive archives the saved state and never saves the project; save or discard its edits first.");
            string mode = args.Value<string>("mode") ?? "compressed";
            ProjectArchivationMode native;
            switch (mode)
            {
                case "compressed": native = ProjectArchivationMode.Compressed; break;
                case "discardRestorableDataAndCompressed": native = ProjectArchivationMode.DiscardRestorableDataAndCompressed; break;
                default: throw new BridgeException("InvalidRequest", "mode must be compressed or discardRestorableDataAndCompressed.");
            }
            string root = ArtifactDirectory(args);
            string name = SafeFileName(project.Name) + "_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zap21";
            string archive = Path.Combine(root, name);
            if (File.Exists(archive) || Directory.Exists(archive)) throw new BridgeException("ArtifactExists", "The planned archive already exists.");
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["mode"] = mode;
            var started = System.Diagnostics.Stopwatch.StartNew();
            project.Archive(new DirectoryInfo(root), name, native);
            if (!File.Exists(archive)) throw new BridgeException("ArchiveFailed", "TIA did not produce the archive.", result);
            if (project.IsModified) throw new BridgeException("ArchiveChangedProject", "The project reports unsaved edits after archiving; it was not saved.", result);
            var artifact = FileArtifact(new FileInfo(archive), "application/octet-stream");
            result["archive"] = artifact;
            result["durationMs"] = started.ElapsedMilliseconds;
            result["archived"] = true;
            result["projectSaved"] = false;
            result["note"] = "Restore it with project_retrieve (archivePath and this sha256) into a new directory.";
            return result;
        }

        // Archive the saved source, retrieve it as a secondary project into a fresh owned directory and close that
        // copy again. Project.SaveAs is not used: it saves unsaved edits and moves the open project to the new location.
        private JObject ProjectCopy(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "project_copy requires a worker-owned instance started with tia_start.");
            var source = SelectProject(args);
            if (source.IsModified) throw new BridgeException("UnsavedProject", "project_copy copies the saved state and never saves the source; save or discard its edits first.");
            string root = ArtifactDirectory(args);
            string archive = SharedMutationPlannedDestination("projectCopyArchive", () => Path.Combine(root, EngineeringPaths.NewRecoveryArchiveName(root)));
            string directory = SharedMutationPlannedDestination("projectCopy", () => EngineeringPaths.NewRecoveryDirectory(root, source.Name));
            if (File.Exists(archive) || Directory.Exists(archive) || File.Exists(directory) || Directory.Exists(directory))
                throw new BridgeException("ArtifactExists", "The planned copy destination already exists.");
            // The copy opens with the source's UMAC login, which arrives only as the Host's sealed envelope for this admitted lease,
            // bound to the source project's path (the credential project_open used). A protected source without one is refused first.
            string sourcePath = source.Path.FullName;
            var login = RoutedCredentials.ParseUmacRequest(args["umac"]);
            if (login == null ? _umacLogins.ContainsKey(sourcePath) : login.Reference == null) AdmittedUmacSlots("project_copy", args);
            SecureString password = login == null ? null : OpenAdmittedUmac("project_copy", sourcePath, login);
            var prompt = new UmacPrompt(login?.UserName, login?.UserType, password);
            var result = Envelope();
            result["source"] = ProjectInfo(source);
            result["destination"] = directory;
            Project copy = null;
            try
            {
                source.Archive(new DirectoryInfo(Path.GetDirectoryName(archive)), Path.GetFileName(archive), ProjectArchivationMode.Compressed);
                if (!File.Exists(archive)) throw new BridgeException("ArchiveFailed", "TIA did not produce the copy archive.");
                var artifact = FileArtifact(new FileInfo(archive));
                artifact["mediaType"] = "application/octet-stream";
                result["archive"] = artifact;
                Directory.CreateDirectory(directory);
                // Secondary mode keeps the open source as the only primary project.
                copy = _portal.Projects.Retrieve(new FileInfo(archive), new DirectoryInfo(directory), prompt.Answer, ProjectOpenMode.Secondary);
                result["project"] = ProjectInfo(copy);
                if (copy.Name != source.Name || !copy.Path.FullName.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new BridgeException("CopyVerificationFailed", "The retrieved copy is not the source project inside its new directory.");
                if (login != null) result["umac"] = UmacRetrievedReport(prompt, copy.Path.FullName);
            }
            catch (Exception exception)
            {
                result["copied"] = false;
                result["failure"] = exception.Message;
                if (copy == null && prompt.Requests > 0)
                {
                    if (ExtractedProject(directory) is string extracted) result["extractedProjectPath"] = extracted;
                    throw prompt.Refusal(exception, "project_copy", sourcePath, result, "TIA did not open the copy: the project is UMAC-protected. The source stays open and unchanged. ");
                }
                throw new BridgeException((exception as BridgeException)?.Code ?? "ProjectCopyFailed", exception.Message, result);
            }
            finally
            {
                password?.Dispose();
                // Two open projects with one name would make every later selector ambiguous.
                if (copy != null)
                    try { copy.Close(); result["copyClosed"] = true; }
                    catch (Exception exception) { result["copyClosed"] = false; result["closeFailure"] = exception.Message; }
            }
            result["copied"] = true;
            result["sourceSaved"] = false;
            return result;
        }
    }
}
