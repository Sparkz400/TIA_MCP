using System;
using System.Collections.Generic;
using Siemens.Engineering;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Deliberately narrow boundary around TiaPortalProcess. Its Dispose method terminates TIA,
    /// unlike disposing an Openness TiaPortal attachment. Never put these process proxies in
    /// using statements, call Dispose, or expose them outside this class. Regression tests
    /// inspect this class's IL to reject disposal calls without running Siemens code.
    /// </summary>
    internal static class PortalProcesses
    {
        /// <summary>includeSessions reads each Portal's AttachedSessions too; only tia_discover asks for them, so status,
        /// lock and reconcile checks keep their previous native calls.</summary>
        internal static IReadOnlyList<PortalProcessInfo> Discover(bool includeSessions = false)
        {
            var result = new List<PortalProcessInfo>();
            var processes = TiaPortal.GetProcesses();
            // Indexing avoids a generated enumerator Dispose, keeping this boundary disposal-free.
            for (int i = 0; i < processes.Count; i++)
            {
                var process = processes[i];
                IList<TiaPortalSession> attached = null; string unavailable = null;
                if (includeSessions)
                {
                    try { attached = process.AttachedSessions; }
                    catch (Exception error) { unavailable = Describe(error); }
                }
                result.Add(new PortalProcessInfo
                {
                    ProcessId = process.Id,
                    Mode = process.Mode.ToString(),
                    ExecutablePath = process.Path?.FullName,
                    ProjectPath = process.ProjectPath?.FullName,
                    Sessions = includeSessions ? Sessions(attached, ref unavailable) : null,
                    SessionsUnavailable = unavailable
                });
            }
            return result;
        }

        /// <summary>The other Openness clients attached to one Portal, or null when the process is gone.</summary>
        internal static IReadOnlyList<OpennessClientRules.SessionView> AttachedSessions(int processId, out string unavailable)
        {
            unavailable = null;
            var processes = TiaPortal.GetProcesses();
            for (int i = 0; i < processes.Count; i++)
            {
                var process = processes[i];
                if (process.Id != processId) continue;
                IList<TiaPortalSession> attached = null;
                try { attached = process.AttachedSessions; }
                catch (Exception error) { unavailable = Describe(error); }
                return Sessions(attached, ref unavailable);
            }
            return null;
        }

        private static string Describe(Exception error) => error.GetType().Name + ": " + error.Message;

        // TiaPortalSession.Dispose disconnects that other client, so sessions are only read, by index, into plain views.
        private static IReadOnlyList<OpennessClientRules.SessionView> Sessions(IList<TiaPortalSession> sessions, ref string unavailable)
        {
            var result = new List<OpennessClientRules.SessionView>();
            try
            {
                for (int i = 0; sessions != null && i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    result.Add(new OpennessClientRules.SessionView
                    {
                        ProcessId = session.ProcessId,
                        ProcessPath = session.ProcessPath?.FullName,
                        IsActive = session.IsActive,
                        AttachTimeUtc = session.AttachTime.ToUniversalTime(),
                        UtilizationSeconds = session.UtilizationTime.TotalSeconds,
                        AccessLevel = session.AccessLevel.ToString(),
                        TrustAuthority = session.TrustAuthority.ToString(),
                        Version = session.Version
                    });
                }
            }
            catch (Exception error) { unavailable = unavailable ?? Describe(error); }
            return result;
        }

        internal static TiaPortal Attach(int processId)
        {
            var processes = TiaPortal.GetProcesses();
            for (int i = 0; i < processes.Count; i++)
            {
                var process = processes[i];
                if (process.Id == processId) return process.Attach();
            }
            throw new BridgeException("ProcessNotFound", "No attachable TIA V21 process has that processId.");
        }

        internal static int CurrentId(TiaPortal portal) => portal.GetCurrentProcess().Id;

        /// <summary>The executable path and installed TIA products of one Portal (at most limit products, each with at most limit
        /// options), copied by index into plain views, or null when the process is gone. A failed product read keeps the path and
        /// sets ProductsError.</summary>
        internal static PortalSoftwareInfo InstalledSoftware(int processId, int limit)
        {
            var processes = TiaPortal.GetProcesses();
            for (int i = 0; i < processes.Count; i++)
            {
                var process = processes[i];
                if (process.Id != processId) continue;
                var info = new PortalSoftwareInfo { ExecutablePath = process.Path?.FullName };
                try
                {
                    var installed = process.InstalledSoftware;
                    for (int p = 0; installed != null && p < installed.Count && info.Products.Count < limit; p++)
                        info.Products.Add(Product(installed[p], limit));
                }
                catch (Exception error) { info.ProductsError = error.Message; }
                return info;
            }
            return null;
        }

        private static PortalProductView Product(TiaPortalProduct product, int limit)
        {
            var view = new PortalProductView { Name = product.Name, Version = product.Version };
            var options = product.Options;
            for (int i = 0; options != null && i < options.Count && view.Options.Count < limit; i++)
                view.Options.Add(new PortalProductView { Name = options[i].Name, Version = options[i].Version });
            return view;
        }
    }

    internal sealed class PortalSoftwareInfo
    {
        internal string ExecutablePath;
        internal readonly List<PortalProductView> Products = new List<PortalProductView>();
        internal string ProductsError;
    }

    internal sealed class PortalProductView
    {
        internal string Name;
        internal string Version;
        internal readonly List<PortalProductView> Options = new List<PortalProductView>();
    }

    internal sealed class PortalProcessInfo
    {
        internal int ProcessId;
        internal string Mode;
        internal string ExecutablePath;
        internal string ProjectPath;
        internal IReadOnlyList<OpennessClientRules.SessionView> Sessions;
        internal string SessionsUnavailable;
    }
}
