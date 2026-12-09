using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;
using EngineeringBridgeException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests
{
    // The source_upsert / type_source_upsert pre-flight (SclReservedIdentifiers): an unquoted reserved name in a declaration
    // is refused offline with line, word and the quoted fix; quoted names, comments, strings and references pass.
    internal static class SclReservedIdentifiersTests
    {
        // The 8 December field case: a UDT member Counter, unquoted.
        private const string FieldType = "TYPE \"Station\"\r\nVERSION : 0.1\r\n   STRUCT\r\n      Position : Int;\r\n      Counter : Int;\r\n   END_STRUCT;\r\nEND_TYPE\r\n";

        internal static Task UnquotedReservedNamesAreRefused()
        {
            var hit = SclReservedIdentifiers.Find(FieldType).Single();
            Check.Equal(5, hit.Line);
            Check.Equal("Counter", hit.Word);
            Check.Equal("\"Counter\"", hit.Quoted);
            Check.Equal("member", hit.Position);
            var error = Refused(FieldType);
            Check.Equal("SclReservedIdentifier", error.Code);
            True(error.Message.StartsWith("Line 5: Counter is a reserved SCL identifier", StringComparison.Ordinal) && error.Message.Contains("Write \"Counter\" instead", StringComparison.Ordinal)
                && error.Message.Contains("Nothing was changed.", StringComparison.Ordinal), error.Message);
            var row = (JObject)error.Details!["identifiers"]![0]!;
            Check.Equal(5, row.Value<int>("line"));
            Check.Equal("Counter", row.Value<string>("word"));
            Check.Equal("\"Counter\"", row.Value<string>("quoted"));
            Check.Equal(1, error.Details.Value<int>("count"));

            // Keywords are case-insensitive; every declaration section and shape is a name position.
            foreach (var (source, word, position) in new[]
            {
                ("TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      counter : Int;\n   END_STRUCT;\nEND_TYPE\n", "counter", "member"),
                ("DATA_BLOCK \"D\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      COUNTER : Int;\n   END_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n", "COUNTER", "member"),
                ("FUNCTION_BLOCK \"F\"\nVERSION : 0.1\n   VAR_INPUT\n      Counter : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n", "Counter", "variable"),
                ("FUNCTION_BLOCK \"F\"\nVERSION : 0.1\n   VAR\n      Counter { ExternalAccessible := 'False'; ExternalVisible := 'False'} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n", "Counter", "variable"),
                ("FUNCTION \"F\" : Void\nVERSION : 0.1\n   VAR_TEMP\n      a, Counter : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n", "Counter", "variable"),
                ("FUNCTION \"F\" : Void\nVERSION : 0.1\n   VAR CONSTANT\n      Counter : Int := 1;\n   END_VAR\nBEGIN\nEND_FUNCTION\n", "Counter", "variable"),
                ("FUNCTION \"F\" : Void\nVERSION : 0.1\n   VAR_TEMP\n      s : Struct\n         Counter : Int;\n      END_STRUCT;\n   END_VAR\nBEGIN\nEND_FUNCTION\n", "Counter", "member"),
                ("TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      Counter : Array[0..1] of Int;\n   END_STRUCT;\nEND_TYPE\n", "Counter", "member"),
            })
            {
                var found = SclReservedIdentifiers.Find(source).Single();
                Check.Equal(word, found.Word);
                Check.Equal(position, found.Position);
                Check.Equal("\"" + word + "\"", found.Quoted);
            }
            return Task.CompletedTask;
        }

        internal static Task QuotedCommentedAndReferencedNamesPass()
        {
            const string source = """
                // Counter : Int;
                (* Counter : Int; (* nested Counter : Int; *) *)
                FUNCTION_BLOCK "Station"
                { S7_Optimized_Access := 'TRUE' }
                VERSION : 0.1
                   VAR_INPUT
                      "Counter" : Int;   // Counter : Int; in a line comment
                      Value { ExternalAccessible := 'False'} : Int;
                      Text : String := 'Counter : Int;';
                      Kind : "Counter";
                      Flags : Array[0..2] of Bool := [TRUE, FALSE, TRUE];
                      Grid : Array[0..1, 0..1] of Int;
                   END_VAR
                   VAR
                      s : Struct
                         "Counter" : Int;
                         (/* Counter : Int; multilingual comment */)
                      END_STRUCT;
                   END_VAR
                BEGIN
                   REGION Counter handling
                      #Counter := #Counter + 1;
                      #s.Counter := 16#FF;
                      "Callee"(Counter := #Counter);
                      CASE #Value OF
                         1: #Text := 'Counter';
                      END_CASE;
                   END_REGION
                END_FUNCTION_BLOCK
                """;
            Check.Equal(0, SclReservedIdentifiers.Find(source).Count);
            SclReservedIdentifiers.Refuse(source);
            // The multilingual comment is a comment for the declaration scan too.
            Check.Equal("Station", EngineeringSources.DeclaredBlocks(source).Single());
            Check.Equal(0, SclReservedIdentifiers.Find("TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      \"Counter\" : Int;\n   END_STRUCT;\nEND_TYPE\n").Count);
            return Task.CompletedTask;
        }

        // A title (TITLE = <text>) is free text to the end of its line and header values are texts: their words neither count
        // as names nor switch the scan into or out of a section, so a real hit after them is still found.
        internal static Task TitlesAndHeaderValuesPass()
        {
            Check.Equal(0, SclReservedIdentifiers.Find("TYPE \"T\"\nTITLE = Motor data type\nVERSION : 0.1\n   STRUCT\n      Speed : Int;\n   END_STRUCT;\nEND_TYPE\n").Count);
            Check.Equal(0, SclReservedIdentifiers.Find("FUNCTION_BLOCK \"F\"\nTITLE = Counter's function block\n{ S7_Optimized_Access := 'TRUE' }\nAUTHOR : Var\nFAMILY : Type\nNAME : Struct\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n").Count);
            var hit = SclReservedIdentifiers.Find("DATA_BLOCK \"D\"\nTITLE = begin of var struct function data\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      Speed : Int;\n      Counter : Int;\n   END_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n").Single();
            Check.Equal(7, hit.Line);
            Check.Equal("Counter", hit.Word);
            Check.Equal("member", hit.Position);
            // The declaration scan of source_upsert reads past a title naming another block kind.
            Check.Equal("F", EngineeringSources.DeclaredBlocks("FUNCTION_BLOCK \"F\"\nTITLE = Replaces FUNCTION_BLOCK Old\nVERSION : 0.1\nBEGIN\nEND_FUNCTION_BLOCK\n").Single());
            // An output assignment Title => ... at the start of a call line is code, not a title.
            var call = EngineeringSources.LexSource("BEGIN\n   #Inst(In := 1,\n   Title => #Speed);\nEND_FUNCTION_BLOCK\n").Select(token => token.Text).ToArray();
            True(call.Contains("Speed") && call.Contains(")") && call.Contains("END_FUNCTION_BLOCK"), string.Join(" ", call));
            // Members, variables and start values called Title or Version are still names, not a title or a header.
            Check.Equal("Title", SclReservedIdentifiers.Find("TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      Title : Int;\n   END_STRUCT;\nEND_TYPE\n").Single().Word);
            Check.Equal("Version", SclReservedIdentifiers.Find("FUNCTION \"F\" : Void\nVERSION : 0.1\n   VAR_TEMP\n      Version : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n").Single().Word);
            Check.Equal("DB start value", SclReservedIdentifiers.Find("DATA_BLOCK \"D\"\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      \"Title\" : Int;\n   END_STRUCT;\nBEGIN\n   Title := 5;\nEND_DATA_BLOCK\n").Single().Position);
            return Task.CompletedTask;
        }

        // The probe matrix, generated and compiled natively (docs/verification/scl-reserved-words-20261208.md): each case is
        // refused here exactly when TIA refused it.
        internal static Task MatrixPositionsMatchTia()
        {
            static string Member(string word) => "TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      " + word + " : Int;\n   END_STRUCT;\nEND_TYPE\n";
            foreach (var word in new[] { "Counter", "Timer", "Name", "Time" })
                Check.Equal(word, SclReservedIdentifiers.Find(Member(word)).Single().Word);
            foreach (var word in new[] { "Step", "Max", "IF", "Value", "T1", "MW0" })
                Check.Equal(0, SclReservedIdentifiers.Find(Member(word)).Count);

            // T1 and MW0 are refused only as the name of a TYPE or block.
            var type = SclReservedIdentifiers.Find("TYPE MW0\nVERSION : 0.1\n   STRUCT\n      a : Int;\n   END_STRUCT;\nEND_TYPE\n").Single();
            Check.Equal("type name", type.Position);
            Check.Equal(1, type.Line);
            var block = SclReservedIdentifiers.Find("FUNCTION T1 : Void\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n").Single();
            Check.Equal("block name", block.Position);
            Check.Equal(0, SclReservedIdentifiers.Find("FUNCTION Step : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n").Count);

            // A DB start value names its member unquoted; a reserved one fails like the declaration.
            var start = SclReservedIdentifiers.Find("DATA_BLOCK \"D\"\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      \"Name\" : Int;\n   END_STRUCT;\nBEGIN\n   Name := 5;\nEND_DATA_BLOCK\n").Single();
            Check.Equal("DB start value", start.Position);
            Check.Equal(8, start.Line);
            // ...also as the first segment of a path or array element, and in an instance DB; not further down the path.
            static string StartValues(string declaration, string values) => "DATA_BLOCK \"D\"\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      " + declaration + "\n   END_STRUCT;\nBEGIN\n   " + values + "\nEND_DATA_BLOCK\n";
            Check.Equal(1, SclReservedIdentifiers.Find(StartValues("\"Name\" : Struct a : Int; END_STRUCT;", "Name.a := 5;")).Count);
            Check.Equal(1, SclReservedIdentifiers.Find(StartValues("\"Name\" : Array[0..1] of Int;", "Name[1] := 5;")).Count);
            Check.Equal(0, SclReservedIdentifiers.Find(StartValues("s : Struct \"Name\" : Int; END_STRUCT;", "s.Name := 5;")).Count);
            Check.Equal(0, SclReservedIdentifiers.Find(StartValues("\"Name\" : Array[0..2] of Bool;", "\"Name\" := [TRUE, FALSE, TRUE];")).Count);
            Check.Equal("Timer", SclReservedIdentifiers.Find("DATA_BLOCK \"Idb\"\nVERSION : 0.1\nNON_RETAIN\n\"Fb\"\nBEGIN\n   Timer := 5;\nEND_DATA_BLOCK\n").Single().Word);

            // Structure words are names too where a name stands: a member Type, a start value Begin.
            var structure = SclReservedIdentifiers.Find("TYPE \"T\"\nVERSION : 0.1\n   STRUCT\n      Type : Int;\n      Version : Int;\n   END_STRUCT;\nEND_TYPE\n");
            Check.Equal("Type,Version", string.Join(",", structure.Select(h => h.Word)));
            Check.Equal("Begin", SclReservedIdentifiers.Find("DATA_BLOCK \"D\"\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      \"Begin\" : Int;\n   END_STRUCT;\nBEGIN\n   Begin := 5;\nEND_DATA_BLOCK\n").Single().Word);

            // Jump labels and GOTO accept reserved words.
            Check.Equal(0, SclReservedIdentifiers.Find("FUNCTION \"F\" : Void\nVERSION : 0.1\nBEGIN\n   GOTO Counter;\n   Counter: ;\nEND_FUNCTION\n").Count);
            return Task.CompletedTask;
        }

        // Every word the sweep probed is decided as TIA decided it (fixtures/scl-reserved-words/refused.json).
        internal static Task SweepResultsAreMatched()
        {
            string folder = Path.Combine(RepositoryRoot(), "fixtures", "scl-reserved-words");
            var refused = JObject.Parse(File.ReadAllText(Path.Combine(folder, "refused.json")));
            var candidates = JObject.Parse(File.ReadAllText(Path.Combine(folder, "candidates.json")));
            var probed = new[] { "keywords", "addresses", "dataTypes" }.SelectMany(group => Words(candidates[group]))
                .Concat(((JObject)candidates["extras"]!).Properties().SelectMany(group => Words(group.Value)))
                .Distinct(StringComparer.Ordinal).ToArray();
            Check.Equal(refused.Value<int>("probed"), probed.Length);
            var decide = new Dictionary<string, Func<string, bool>>
            {
                ["member"] = SclReservedIdentifiers.IsReserved,
                ["db-start-value"] = SclReservedIdentifiers.IsReservedStartValue,
                ["type-name"] = word => SclReservedIdentifiers.IsReservedName("TYPE", word),
                ["block-name"] = word => SclReservedIdentifiers.IsReservedName("FUNCTION", word),
                ["fb-name"] = word => SclReservedIdentifiers.IsReservedName("FUNCTION_BLOCK", word),
                ["db-name"] = word => SclReservedIdentifiers.IsReservedName("DATA_BLOCK", word),
                ["ob-name"] = word => SclReservedIdentifiers.IsReservedName("ORGANIZATION_BLOCK", word),
            };
            var positions = ((JObject)refused["refused"]!).Properties().ToArray();
            True(positions.Length >= 3 && positions.All(position => decide.ContainsKey(position.Name)), "positions: " + string.Join(", ", positions.Select(p => p.Name)));
            var wrong = positions.SelectMany(position =>
            {
                var tia = new HashSet<string>(Words(position.Value), StringComparer.Ordinal);
                return probed.Where(word => decide[position.Name](word) != tia.Contains(word)).Select(word => position.Name + " " + word);
            }).ToArray();
            True(wrong.Length == 0, "decided unlike TIA: " + string.Join(", ", wrong));
            return Task.CompletedTask;
        }

        internal static Task SeveralNamesAreListedAndCapped()
        {
            var lines = Enumerable.Range(0, SclReservedIdentifiers.MaxReported + 5).Select(_ => "      Counter : Int;");
            string source = "FUNCTION_BLOCK \"F\"\nVERSION : 0.1\n   VAR\n" + string.Join("\n", lines) + "\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";
            var error = Refused(source);
            Check.Equal(SclReservedIdentifiers.MaxReported + 5, error.Details!.Value<int>("count"));
            Check.Equal(SclReservedIdentifiers.MaxReported, ((JArray)error.Details["identifiers"]!).Count);
            Check.Equal(true, error.Details.Value<bool>("truncated"));
            True(error.Message.StartsWith((SclReservedIdentifiers.MaxReported + 5) + " declared names are reserved", StringComparison.Ordinal)
                && error.Message.Contains("line 4 Counter -> \"Counter\"", StringComparison.Ordinal), error.Message);
            return Task.CompletedTask;
        }

        // No false positive on any SCL, UDT or DB source the repository carries: fixtures (several generated by TIA) and built-in sources.
        internal static Task RepositorySourcesPass()
        {
            string root = RepositoryRoot();
            // Includes TIA's own generated sources of names that need quotes (fixtures/scl-reserved-words/*.generated.*).
            var files = new[] { "*.scl", "*.udt", "*.db" }.SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(root, "fixtures"), pattern, SearchOption.AllDirectories)).ToArray();
            True(files.Length >= 50, "fixture corpus found: " + files.Length);
            foreach (var file in files)
            {
                var hits = SclReservedIdentifiers.Find(File.ReadAllText(file));
                True(hits.Count == 0, Path.GetRelativePath(root, file) + ": " + string.Join(", ", hits.Select(h => h.Line + " " + h.Word)));
            }
            Check.Equal(0, SclReservedIdentifiers.Find(EngineeringSources.SclFixture("Gate")).Count);
            return Task.CompletedTask;
        }

        private static EngineeringBridgeException Refused(string source)
        {
            try { SclReservedIdentifiers.Refuse(source); }
            catch (EngineeringBridgeException error) { return error; }
            throw new InvalidOperationException("Expected SclReservedIdentifier.");
        }

        private static IEnumerable<string> Words(JToken? array) => ((JArray)array!).Select(word => (string)word!);

        private static void True(bool value, string label) { if (!value) throw new InvalidOperationException(label); }

        private static string RepositoryRoot()
        {
            for (var current = new DirectoryInfo(AppContext.BaseDirectory); current != null; current = current.Parent)
                if (File.Exists(Path.Combine(current.FullName, "fixtures", "scl-reserved-words", "candidates.json"))) return current.FullName;
            throw new InvalidOperationException("The repository fixtures are missing.");
        }
    }
}
