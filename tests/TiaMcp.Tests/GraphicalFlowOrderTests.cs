using System.Xml.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests
{
    // The LAD/FBD power-flow hint of block XML preparation (GraphicalFlowOrder): a warning, never a refusal.
    internal static class GraphicalFlowOrderTests
    {
        private static readonly string Native = Path.Combine(RepositoryRoot(), "fixtures", "typed-graphical", "native", "Tgp_Boolean_LAD.xml");

        internal static Task PartListedBeforeItsFeederIsNamed()
        {
            var document = XDocument.Load(Native);
            Check.Equal(0, GraphicalFlowOrder.Find(document).Count);
            Check.Equal<string?>(null, GraphicalFlowOrder.Warning(document));
            // Move contact 26 to the end of Parts: the OR box 27 it feeds is now listed before it.
            var parts = document.Descendants().Single(e => e.Name.LocalName == "Parts");
            var moved = parts.Elements().Single(e => (string)e.Attribute("UId") == "26");
            moved.Remove();
            parts.Add(moved);
            var finding = GraphicalFlowOrder.Find(document).Single();
            Check.Equal("27", finding.Part);
            Check.Equal("26", finding.FedBy);
            string warning = GraphicalFlowOrder.Warning(document)!;
            True(warning.Contains("part UId 27 is listed before part UId 26 that feeds it", StringComparison.Ordinal), warning);
            return Task.CompletedTask;
        }

        // Every native LAD/FBD export the repository carries keeps a feeding part first, so the hint stays silent on TIA's own XML.
        internal static Task RepositoryExportsPass()
        {
            string root = RepositoryRoot();
            var files = Directory.EnumerateFiles(Path.Combine(root, "fixtures"), "*.xml", SearchOption.AllDirectories)
                .Where(file => File.ReadAllText(file).Contains("FlgNet", StringComparison.Ordinal)).ToArray();
            True(files.Length >= 100, "fixture corpus found: " + files.Length);
            foreach (var file in files)
            {
                XDocument document;
                try { document = XDocument.Load(file); }
                catch (System.Xml.XmlException) { continue; }
                var findings = GraphicalFlowOrder.Find(document);
                True(findings.Count == 0, Path.GetRelativePath(root, file) + ": " + string.Join(", ", findings.Select(f => f.Network + " " + f.Part + "<" + f.FedBy)));
            }
            return Task.CompletedTask;
        }

        private static void True(bool value, string label) { if (!value) throw new InvalidOperationException(label); }

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }
}
