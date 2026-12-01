using System.Text;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// source_upsert payload.patch: edit parsing, the base hash, exact old lines, line endings and the unified diff (SourcePatchRules).
internal static class SourcePatchChecks
{
    private const string Fc = "FUNCTION \"Scale\" : Void\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\n   VAR_INPUT \r\n      In : Int;\r\n   END_VAR\r\n\r\nBEGIN\r\n\t#Out := #In * 2;\r\n\t#Ok := TRUE;\r\nEND_FUNCTION\r\n\r\n";

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        string Refused(Action action) { try { action(); } catch (BridgeException error) { return error.Code; } return null; }
        string Message(Action action) { try { action(); } catch (BridgeException error) { return error.Message; } return null; }
        static JObject Patch(params JObject[] edits) => new JObject { ["baseSha256"] = new string('a', 64), ["edits"] = new JArray(edits.Cast<object>().ToArray()) };
        static JObject Edit(int line, string expected, object text = null, string[] before = null, string[] after = null, bool withText = true)
        {
            var edit = new JObject { ["line"] = line, ["expected"] = expected };
            if (withText) edit["text"] = text == null ? JValue.CreateNull() : JToken.FromObject(text);
            if (before != null) edit["insertBefore"] = new JArray(before.Cast<object>().ToArray());
            if (after != null) edit["insertAfter"] = new JArray(after.Cast<object>().ToArray());
            return edit;
        }
        SourcePatchRules.Result Apply(params JObject[] edits) => SourcePatchRules.Apply(Fc, SourcePatchRules.ParseEdits(Patch(edits)), "Scale.scl");

        // The base: the SHA-256 of the generated file bytes, as block_read format=generatedSource reports it.
        byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Fc)).ToArray();
        string sha = SourcePatchRules.Sha256(bom);
        Check(sha.Length == 64 && sha == sha.ToLowerInvariant() && sha != SourcePatchRules.Sha256(Encoding.UTF8.GetBytes(Fc)), "the base hash covers the exact bytes, byte order mark included");
        Check(Refused(() => SourcePatchRules.RequireBase(sha.ToUpperInvariant(), sha)) == null, "a matching base passes, hex case ignored");
        Check(Refused(() => SourcePatchRules.RequireBase(new string('0', 64), sha)) == "SourcePatchBaseMismatch"
              && Message(() => SourcePatchRules.RequireBase(new string('0', 64), sha)).Contains(sha), "another base refuses with SourcePatchBaseMismatch and names the current hash");
        Check(SourcePatchRules.BaseSha256(new JObject { ["baseSha256"] = sha.ToUpperInvariant() }) == sha, "baseSha256 is read as lower-case hex");
        foreach (var bad in new JToken[] { null, "abc", new string('g', 64), 5 })
            Check(Refused(() => SourcePatchRules.BaseSha256(new JObject { ["baseSha256"] = bad })) == "InvalidRequest", "baseSha256 must be 64 hex characters: " + (bad?.ToString() ?? "missing"));

        // Decoding: UTF-8 with or without BOM, UTF-16 with BOM; anything else refuses instead of guessing a code page.
        Check(SourcePatchRules.Decode(bom) == Fc && SourcePatchRules.Decode(Encoding.UTF8.GetBytes(Fc)) == Fc
              && SourcePatchRules.Decode(new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes(Fc)).ToArray()) == Fc, "UTF-8 and UTF-16 generated sources decode");
        Check(Refused(() => SourcePatchRules.Decode(new byte[] { 0x41, 0xE4, 0x42 })) == "UnsupportedSourceEncoding", "a code-page source refuses with UnsupportedSourceEncoding");

        // Lines: 1-based, each with its own terminator; a final line break ends the last line.
        var lines = SourcePatchRules.Split(Fc);
        Check(lines.Count == 12 && lines[0].Text == "FUNCTION \"Scale\" : Void" && lines[3].Text == "   VAR_INPUT " && lines[11].Text == "" && lines.All(l => l.Terminator == "\r\n"),
              "CRLF source splits into its lines, trailing blanks kept, no phantom last line");
        Check(SourcePatchRules.Split("a\nb\r\nc").Select(l => l.Terminator).SequenceEqual(new[] { "\n", "\r\n", "" }) && SourcePatchRules.Split("").Count == 0, "mixed endings and a missing final break are kept per line");

        // Replace, delete and insert, against the original numbering.
        var replaced = Apply(Edit(9, "\t#Out := #In * 2;", "\t#Out := #In * 3;"));
        Check(replaced.Text == Fc.Replace("#In * 2", "#In * 3") && replaced.Added == 1 && replaced.Removed == 1 && replaced.LineCountAfter == 12, "a replaced line keeps every other byte and the CRLF endings");
        var deleted = Apply(Edit(10, "\t#Ok := TRUE;"));
        Check(deleted.Text == Fc.Replace("\t#Ok := TRUE;\r\n", "") && deleted.Removed == 1 && deleted.Added == 0 && deleted.LineCountAfter == 11, "text null deletes the line");
        var inserted = Apply(Edit(5, "      In : Int;", before: new[] { "      Gain : Int;" }, after: new[] { "      Offset : Int;" }, withText: false));
        Check(inserted.Text == Fc.Replace("      In : Int;\r\n", "      Gain : Int;\r\n      In : Int;\r\n      Offset : Int;\r\n") && inserted.Added == 2 && inserted.Removed == 0,
              "insertBefore and insertAfter add lines around a kept, checked anchor with the file's line ending");
        var several = Apply(Edit(10, "\t#Ok := TRUE;", "\t#Ok := #In > 0;"), Edit(1, "FUNCTION \"Scale\" : Void", "FUNCTION \"Scale\" : Void // patched"), Edit(9, "\t#Out := #In * 2;", null, after: new[] { "\t#Out := #In * 4;" }));
        Check(several.Text == Fc.Replace("Void\r\n", "Void // patched\r\n").Replace("\t#Out := #In * 2;\r\n", "\t#Out := #In * 4;\r\n").Replace("#Ok := TRUE", "#Ok := #In > 0") && several.EditCount == 3,
              "edits in any order apply against the original line numbers");
        var lf = SourcePatchRules.Apply("a\nb\nc", SourcePatchRules.ParseEdits(Patch(Edit(3, "c", "C", after: new[] { "d" }))), "x.scl");
        Check(lf.Text == "a\nb\nC\nd", "LF endings and a missing final line break are preserved");

        // The unified diff, as diff -u with three lines of context.
        Check(replaced.Diff == "--- a/Scale.scl\n+++ b/Scale.scl\n@@ -6,7 +6,7 @@\n    END_VAR\n \n BEGIN\n-\t#Out := #In * 2;\n+\t#Out := #In * 3;\n \t#Ok := TRUE;\n END_FUNCTION\n \n", "a one-line replacement diffs as one hunk with context");
        Check(inserted.Diff.Contains("@@ -2,7 +2,9 @@\n") && inserted.Diff.Contains("\n+      Gain : Int;\n       In : Int;\n+      Offset : Int;\n"), "inserted lines diff as additions around the anchor");
        Check(several.Diff.Split('\n').Count(line => line.StartsWith("@@", StringComparison.Ordinal)) == 2, "changes more than six lines apart form separate hunks");
        var far = SourcePatchRules.Apply(string.Concat(Enumerable.Range(1, 40).Select(i => "L" + i + "\r\n")), SourcePatchRules.ParseEdits(Patch(Edit(2, "L2", "X"), Edit(30, "L30"))), "f.scl");
        Check(far.Diff.Contains("@@ -1,5 +1,5 @@\n") && far.Diff.Contains("@@ -27,7 +27,6 @@\n") && far.LineCountAfter == 39, "hunk headers count old and new lines per hunk");
        var head = SourcePatchRules.Apply("a\r\nb\r\n", SourcePatchRules.ParseEdits(Patch(Edit(1, "a", "A"))), "h.scl");
        Check(head.Diff == "--- a/h.scl\n+++ b/h.scl\n@@ -1,2 +1,2 @@\n-a\n+A\n b\n", "a change in the first line starts its hunk at line 1");

        // Exact old lines: whitespace and case count; the refusal names the edit and the line.
        Check(Refused(() => Apply(Edit(4, "   VAR_INPUT", "x"))) == "SourcePatchLineMismatch", "a trailing blank is part of the line");
        Check(Message(() => Apply(Edit(9, "\t#out := #In * 2;", "x"))).StartsWith("patch.edits[0]: line 9 is \"\t#Out := #In * 2;\"", StringComparison.Ordinal), "the mismatch names the edit, the line and its current text");
        Check(Refused(() => Apply(Edit(13, "", "x"))) == "SourcePatchLineMismatch" && Message(() => Apply(Edit(13, "", "x"))).Contains("12 lines"), "a line past the end refuses with the line count");

        // Edit shape.
        Check(Refused(() => SourcePatchRules.ParseEdits(new JObject { ["baseSha256"] = sha, ["edits"] = new JArray() })) == "InvalidRequest", "at least one edit");
        Check(Refused(() => SourcePatchRules.ParseEdits(new JObject { ["baseSha256"] = sha, ["edits"] = new JArray(Edit(1, "a", "b")), ["source"] = "x" })) == "InvalidRequest", "patch takes only baseSha256 and edits");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(0, "a", "b")))) == "InvalidRequest" && Refused(() => SourcePatchRules.ParseEdits(Patch(new JObject { ["line"] = 1.5, ["expected"] = "a", ["text"] = "b" }))) == "InvalidRequest",
              "line is a 1-based integer");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(new JObject { ["line"] = 1, ["text"] = "b" }))) == "InvalidRequest", "expected is required");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(1, "a", withText: false)))) == "InvalidRequest", "an edit must change something");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(1, "a", "a")))) == "InvalidRequest", "replacing a line with its own text refuses");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(1, "a", "b\r\nc")))) == "InvalidRequest" && Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(1, "a", after: new[] { "x\ny" }, withText: false)))) == "InvalidRequest",
              "texts are single lines; more lines go into insertBefore or insertAfter");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Edit(1, "a", 5)))) == "InvalidRequest", "text is a string or null");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(new JObject { ["line"] = 1, ["expected"] = "a", ["insertAfter"] = new JArray() }))) == "InvalidRequest", "insertions are nonempty arrays");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(new JObject { ["line"] = 1, ["expected"] = "a", ["text"] = "b", ["replace"] = true }))) == "InvalidRequest", "unknown edit fields refuse");
        Check(Message(() => SourcePatchRules.ParseEdits(Patch(Edit(3, "a", "b"), Edit(1, "x", "y"), Edit(3, "a", null)))).StartsWith("patch.edits[0] and patch.edits[2] both edit line 3", StringComparison.Ordinal), "one line edited twice refuses, naming both edits");
        Check(Refused(() => SourcePatchRules.ParseEdits(Patch(Enumerable.Range(1, SourcePatchRules.MaxEdits + 1).Select(i => Edit(i, "a", "b")).ToArray()))) == "InvalidRequest", "the edit count is bounded");
        Check(Refused(() => SourcePatchRules.Apply("a\r\n", SourcePatchRules.ParseEdits(Patch(Edit(1, "a", null, after: new[] { "a" }))), "n.scl")) == "InvalidRequest", "edits that leave the source unchanged refuse");
        return count;
    }
}
