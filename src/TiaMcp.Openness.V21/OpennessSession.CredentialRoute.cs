using System.Collections.Generic;
using System.IO;
using System.Security;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // The session state of the Host credential route; the checks are in RoutedCredentials. The envelopes of one admitted
    // dispatch are opened at the native call and cleared when the dispatch returns.
    internal sealed partial class OpennessSession
    {
        private Dictionary<string, byte[]> _routedCredentials;

        // The public slots {slot, vaultName, reference, binding} the admitted fresh change apply or UMAC retrieve/copy needs, or null.
        private JArray SharedMutationCredentials()
        {
            if (_sharedMutationOperation == "project_retrieve" || _sharedMutationOperation == "project_copy") return AdmittedUmacSlots(_sharedMutationOperation, _sharedMutationArguments);
            if (_sharedMutationOperation != "change_apply" || !_changes.TryGetValue(_sharedMutationArguments.Value<string>("changeId") ?? "", out var change)) return null;
            return change.IdempotencyKey == null ? change.Preview?["credentials"] as JArray : null;
        }

        // A UMAC retrieve or copy names its slot at mutation_begin, before the Host writes an admission record. A user without a
        // reference, or a copy of a project this session opened with a UMAC login but sent without one, is refused here with the
        // exact binding to store, so nothing is archived, extracted or admitted.
        private JArray AdmittedUmacSlots(string operation, JObject args)
        {
            var request = RoutedCredentials.ParseUmacRequest(args["umac"]);
            string source = AdmittedUmacSource(operation, args);
            if (request == null)
            {
                if (operation == "project_copy" && _umacLogins.TryGetValue(source, out var opened))
                    throw new BridgeException("UmacCredentialRequired", "This project was opened with a UMAC login for " + opened.UserName +
                        "; project_copy retrieves the copy with the same login. Pass umacUserName, umacUserType and a umacCredential bound to expectedBinding (this project's path: the credential project_open used, if it opened this path). Nothing was archived or copied.",
                        RoutedCredentials.UmacRoute(operation, source, opened.UserName, opened.UserType));
                return null;
            }
            if (request.Reference == null)
                throw new BridgeException("UmacCredentialRequired", "No umacCredential was given. Store the password for " + request.UserName +
                    " under expectedBinding with the local credential CLI and call " + operation + " again with the reference. Nothing was archived, retrieved or admitted.",
                    RoutedCredentials.UmacRoute(operation, source, request.UserName, request.UserType, request.VaultName));
            return RoutedCredentials.UmacSlots(request, source);
        }

        // The exact source a UMAC retrieve or copy credential is bound to: the archive file, or the open project being copied.
        private string AdmittedUmacSource(string operation, JObject args) => operation == "project_retrieve"
            ? new FileInfo(Path.GetFullPath(args.Value<string>("archivePath"))).FullName
            : SelectProject(args).Path.FullName;

        private SecureString OpenAdmittedUmac(string operation, string source, RoutedCredentials.UmacRequest request) =>
            RoutedCredentials.OpenAdmittedUmac(RoutedCredentials.UmacSlots(request, source), _routedCredentials, _sharedMutationToken, operation, source, request);

        private void AcceptRoutedCredentials(JObject args) => _routedCredentials = RoutedCredentials.Accept(args["credentials"], SharedMutationCredentials());

        private void ClearRoutedCredentials()
        {
            RoutedCredentials.Clear(_routedCredentials);
            _routedCredentials = null;
        }

        // Opens before the checkpoint (then disposed) so a missing or mismatched credential refuses with nothing saved or archived.
        private void RequireRoutedCredentials(EngineeringChange change)
        {
            foreach (var row in change.Preview["credentials"] as JArray ?? new JArray()) OpenRoutedCredential(change, row.Value<string>("slot")).Dispose();
        }

        private SecureString OpenRoutedCredential(EngineeringChange change, string slot) =>
            RoutedCredentials.Open(change.Preview["credentials"] as JArray, _routedCredentials, _sharedMutationToken, change.Id, change.PreviewHash, slot);
    }
}
