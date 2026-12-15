#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Prepare-time hint for hand-edited LAD/FBD block XML: a Part or Call listed before a Part or Call that feeds one of its
    /// pins (a Wire from the feeder's NameCon to its NameCon). Every native V21 export in the repository and in the field runs
    /// keeps the feeder first. On 15 December TIA refused one such document ("No import will be performed ... Die Elemente
    /// müssen nach dem Stromfluss sortiert werden", a contact appended after the parts of later branches in front of a box EN),
    /// but it imported another on 8 December whose networks list four parts after the parts they feed. The order alone does
    /// not decide TIA's refusal, so this only warns; it never refuses. The wire order does not matter: native exports list a
    /// part's output wire before its input wires (fixtures/typed-graphical/native/Tgp_Boolean_LAD.xml).
    /// </summary>
    internal static class GraphicalFlowOrder
    {
        internal const int MaxReported = 5;

        internal sealed class Finding
        {
            internal string Network, Part, FedBy;
        }

        internal static List<Finding> Find(XDocument document)
        {
            var findings = new List<Finding>();
            foreach (var network in document.Descendants().Where(e => e.Name.LocalName == "FlgNet"))
            {
                var parts = network.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts");
                var wires = network.Elements().FirstOrDefault(e => e.Name.LocalName == "Wires");
                if (parts == null || wires == null) continue;
                var position = new Dictionary<string, int>(StringComparer.Ordinal);
                int index = 0;
                foreach (var part in parts.Elements())
                {
                    string uid = (string)part.Attribute("UId");
                    if ((part.Name.LocalName == "Part" || part.Name.LocalName == "Call") && uid != null) position[uid] = index;
                    index++;
                }
                string unit = (string)network.Ancestors().FirstOrDefault(e => e.Name.LocalName == "SW.Blocks.CompileUnit")?.Attribute("ID");
                foreach (var wire in wires.Elements())
                {
                    // The first connection of a wire is its source; a NameCon source is a part's output pin.
                    var connections = wire.Elements().ToList();
                    if (connections.Count < 2 || connections[0].Name.LocalName != "NameCon") continue;
                    string source = (string)connections[0].Attribute("UId");
                    if (source == null || !position.TryGetValue(source, out int sourceAt)) continue;
                    foreach (var target in connections.Skip(1).Where(c => c.Name.LocalName == "NameCon"))
                    {
                        string fed = (string)target.Attribute("UId");
                        if (fed != null && position.TryGetValue(fed, out int fedAt) && fedAt < sourceAt && !findings.Any(f => f.Network == unit && f.Part == fed))
                            findings.Add(new Finding { Network = unit, Part = fed, FedBy = source });
                    }
                }
            }
            return findings;
        }

        /// <summary>The preview warning for <see cref="Find"/>'s findings, or null when there are none.</summary>
        internal static string Warning(XDocument document)
        {
            var findings = Find(document);
            if (findings.Count == 0) return null;
            return "Power-flow order: " + string.Join("; ", findings.Take(MaxReported).Select(f => "network " + (f.Network ?? "?") + ": part UId " + f.Part + " is listed before part UId " + f.FedBy + " that feeds it"))
                + (findings.Count > MaxReported ? "; and " + (findings.Count - MaxReported) + " more" : "")
                + ". TIA exports list a feeding part first. TIA V21 refused one such document with \"Die Elemente müssen nach dem Stromfluss sortiert werden\" (no import performed) and accepted others; place each new part right after the part that feeds it to be safe.";
        }
    }
}
