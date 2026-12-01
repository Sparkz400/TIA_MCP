#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // source_upsert with payload.patch: line edits against the block's own generated source. The worker generates the
    // block's external source at preparation (the same native call as block_read format=generatedSource), compares the
    // SHA-256 of the generated file bytes with patch.baseSha256, checks every edited line's exact old text, applies the
    // edits against the original line numbers, and hands the patched text to the ordinary source_upsert preparation.
    // Pure text rules: tests/TiaMcp.HardwareEngineering.Tests compiles this file, and its BridgeException has no details,
    // so every refusal names the edit index and line in its message.
    internal static class SourcePatchRules
    {
        internal const int MaxEdits = 1000;
        internal const int MaxInsertedLines = 10000;
        internal const int MaxLineLength = 16384;
        internal const int DiffContext = 3;
        // The diff kept inline in the preview; the complete diff is always written as an artifact.
        internal const int MaxInlineDiff = 64 * 1024;

        // Fields a patch payload derives from the generated source; a caller may repeat language and expectedBlockNames
        // only with the derived values.
        internal static readonly string[] ReplacedFields = { "source", "sourceRef", "inputReference" };

        internal sealed class Edit
        {
            internal int Index, Line;
            internal string Expected;
            // Replace: text is the new line, or null to delete the line. Without replace the line is kept unchanged.
            internal bool Replace;
            internal string Text;
            internal string[] Before = Array.Empty<string>(), After = Array.Empty<string>();
        }

        internal sealed class Line
        {
            internal string Text, Terminator;
        }

        internal sealed class Result
        {
            internal string Text, Diff;
            internal int Added, Removed, LineCountBefore, LineCountAfter, EditCount;
        }

        internal static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>patch: {baseSha256, edits:[{line, expected, text?, insertBefore?, insertAfter?}]}.</summary>
        internal static string BaseSha256(JObject patch)
        {
            string value = patch?["baseSha256"]?.Type == JTokenType.String ? patch.Value<string>("baseSha256") : null;
            if (value == null || value.Length != 64 || value.Any(c => !Uri.IsHexDigit(c)))
                throw new BridgeException("InvalidRequest", "patch.baseSha256 must be the 64-hex SHA-256 of the block's generated source (block_read format=generatedSource, source.sha256).");
            return value.ToLowerInvariant();
        }

        internal static Edit[] ParseEdits(JObject patch)
        {
            var other = patch.Properties().Select(p => p.Name).FirstOrDefault(name => name != "baseSha256" && name != "edits");
            if (other != null) throw new BridgeException("InvalidRequest", "patch accepts only baseSha256 and edits; " + other + " is not a patch field.");
            if (!(patch["edits"] is JArray array) || array.Count < 1 || array.Count > MaxEdits)
                throw new BridgeException("InvalidRequest", "patch.edits must be an array of 1.." + MaxEdits + " line edits.");
            var edits = new List<Edit>();
            int inserted = 0;
            for (int index = 0; index < array.Count; index++)
            {
                string at = "patch.edits[" + index + "]";
                if (!(array[index] is JObject item)) throw new BridgeException("InvalidRequest", at + " must be an object.");
                var unknown = item.Properties().Select(p => p.Name).FirstOrDefault(name => name != "line" && name != "expected" && name != "text" && name != "insertBefore" && name != "insertAfter");
                if (unknown != null) throw new BridgeException("InvalidRequest", at + ": " + unknown + " is not an edit field (line, expected, text, insertBefore, insertAfter).");
                if (item["line"]?.Type != JTokenType.Integer || item.Value<long>("line") < 1 || item.Value<long>("line") > int.MaxValue)
                    throw new BridgeException("InvalidRequest", at + ".line must be a 1-based line number of the generated source.");
                if (item["expected"]?.Type != JTokenType.String)
                    throw new BridgeException("InvalidRequest", at + ".expected must be the exact current text of that line (without its line break).");
                var edit = new Edit { Index = index, Line = item.Value<int>("line"), Expected = item.Value<string>("expected") };
                RequireOneLine(edit.Expected, at + ".expected");
                if (item.Property("text") != null)
                {
                    var text = item["text"];
                    if (text.Type != JTokenType.String && text.Type != JTokenType.Null)
                        throw new BridgeException("InvalidRequest", at + ".text must be the new line text, or null to delete the line.");
                    edit.Replace = true;
                    edit.Text = text.Type == JTokenType.Null ? null : text.Value<string>();
                    if (edit.Text != null) RequireOneLine(edit.Text, at + ".text");
                }
                edit.Before = Lines(item, "insertBefore", at);
                edit.After = Lines(item, "insertAfter", at);
                if (!edit.Replace && edit.Before.Length == 0 && edit.After.Length == 0)
                    throw new BridgeException("InvalidRequest", at + " changes nothing: give text (null deletes the line), insertBefore or insertAfter.");
                if (edit.Replace && edit.Text != null && edit.Text == edit.Expected && edit.Before.Length == 0 && edit.After.Length == 0)
                    throw new BridgeException("InvalidRequest", at + " replaces line " + edit.Line + " with its own text; drop it.");
                inserted += edit.Before.Length + edit.After.Length;
                if (inserted > MaxInsertedLines) throw new BridgeException("InvalidRequest", "The edits insert more than " + MaxInsertedLines + " lines; send the whole source instead.");
                edits.Add(edit);
            }
            var twice = edits.GroupBy(edit => edit.Line).FirstOrDefault(group => group.Count() > 1);
            if (twice != null)
                throw new BridgeException("InvalidRequest", "patch.edits[" + twice.First().Index + "] and patch.edits[" + twice.Skip(1).First().Index + "] both edit line " + twice.Key + "; merge them into one edit.");
            return edits.OrderBy(edit => edit.Line).ToArray();
        }

        /// <summary>Refuses when the generated source is not the one the edits were written against.</summary>
        internal static void RequireBase(string expectedSha256, string actualSha256)
        {
            if (!string.Equals(expectedSha256, actualSha256, StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("SourcePatchBaseMismatch", "The block's generated source has SHA-256 " + actualSha256 + ", not patch.baseSha256 " + expectedSha256 +
                    ". The block changed since its source was read (or the edits were built on another export). Read it again with block_read format=generatedSource and rebuild the edits. Nothing was changed.");
        }

        /// <summary>Decodes generated source bytes: UTF-8 (with or without BOM) or UTF-16 with BOM; anything else refuses.</summary>
        internal static string Decode(byte[] bytes)
        {
            try
            {
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
                if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
                if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            { throw new BridgeException("UnsupportedSourceEncoding", "The generated source is neither UTF-8 nor UTF-16 with a byte order mark; a line patch cannot be applied safely. Send the whole source instead. Nothing was changed."); }
        }

        /// <summary>The text as lines with their own terminators (CRLF, LF or CR). A final line break ends the last line; it
        /// does not start an empty one.</summary>
        internal static List<Line> Split(string text)
        {
            var lines = new List<Line>();
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\r' && text[i] != '\n') continue;
                int length = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                lines.Add(new Line { Text = text.Substring(start, i - start), Terminator = text.Substring(i, length) });
                i += length - 1;
                start = i + 1;
            }
            if (start < text.Length) lines.Add(new Line { Text = text.Substring(start), Terminator = "" });
            return lines;
        }

        /// <summary>Applies the edits to the generated source text. Line numbers and expected texts refer to the original.</summary>
        internal static Result Apply(string original, Edit[] edits, string name)
        {
            var lines = Split(original);
            string newline = lines.Select(line => line.Terminator).FirstOrDefault(t => t.Length > 0) ?? "\r\n";
            bool finalBreak = lines.Count == 0 || lines[lines.Count - 1].Terminator.Length > 0;
            foreach (var edit in edits)
            {
                string at = "patch.edits[" + edit.Index + "]";
                if (edit.Line > lines.Count)
                    throw new BridgeException("SourcePatchLineMismatch", at + ": line " + edit.Line + " does not exist; the generated source has " + lines.Count + " lines. Nothing was changed.");
                string actual = lines[edit.Line - 1].Text;
                if (!string.Equals(actual, edit.Expected, StringComparison.Ordinal))
                    throw new BridgeException("SourcePatchLineMismatch", at + ": line " + edit.Line + " is " + Quote(actual) + ", not the expected " + Quote(edit.Expected) +
                        ". Whitespace and case count. Nothing was changed.");
            }
            // One operation per output row: ' ' kept, '-' removed, '+' added, with the old and new line numbers.
            var ops = new List<Op>();
            var byLine = edits.ToDictionary(edit => edit.Line);
            int oldNo = 0, newNo = 0;
            for (int index = 0; index < lines.Count; index++)
            {
                var line = lines[index];
                oldNo++;
                byLine.TryGetValue(oldNo, out var edit);
                if (edit != null) foreach (string text in edit.Before) ops.Add(new Op { Kind = '+', Text = text, Old = oldNo - 1, New = ++newNo });
                if (edit != null && edit.Replace)
                {
                    ops.Add(new Op { Kind = '-', Text = line.Text, Old = oldNo, New = newNo, Terminator = line.Terminator });
                    if (edit.Text != null) ops.Add(new Op { Kind = '+', Text = edit.Text, Old = oldNo, New = ++newNo, Terminator = line.Terminator });
                }
                else ops.Add(new Op { Kind = ' ', Text = line.Text, Old = oldNo, New = ++newNo, Terminator = line.Terminator });
                if (edit != null) foreach (string text in edit.After) ops.Add(new Op { Kind = '+', Text = text, Old = oldNo, New = ++newNo });
            }
            var output = ops.Where(op => op.Kind != '-').ToList();
            var builder = new StringBuilder();
            for (int index = 0; index < output.Count; index++)
            {
                bool last = index == output.Count - 1;
                string terminator = string.IsNullOrEmpty(output[index].Terminator) ? newline : output[index].Terminator;
                builder.Append(output[index].Text);
                if (!last || finalBreak) builder.Append(terminator);
            }
            string patched = builder.ToString();
            if (patched == original) throw new BridgeException("InvalidRequest", "The edits leave the generated source unchanged. Nothing was changed.");
            return new Result
            {
                Text = patched, Diff = UnifiedDiff(ops, name), EditCount = edits.Length,
                Added = ops.Count(op => op.Kind == '+'), Removed = ops.Count(op => op.Kind == '-'),
                LineCountBefore = lines.Count, LineCountAfter = output.Count,
            };
        }

        private sealed class Op
        {
            internal char Kind;
            internal string Text, Terminator;
            internal int Old, New;
        }

        // A unified diff (as diff -u) with DiffContext lines of context around each change.
        private static string UnifiedDiff(List<Op> ops, string name)
        {
            var builder = new StringBuilder();
            builder.Append("--- a/").Append(name).Append('\n').Append("+++ b/").Append(name).Append('\n');
            var changed = Enumerable.Range(0, ops.Count).Where(i => ops[i].Kind != ' ').ToList();
            int position = 0;
            while (position < changed.Count)
            {
                int first = changed[position], last = first;
                while (position + 1 < changed.Count && changed[position + 1] - last <= 2 * DiffContext + 1) last = changed[++position];
                position++;
                int from = Math.Max(0, first - DiffContext), to = Math.Min(ops.Count - 1, last + DiffContext);
                var hunk = ops.GetRange(from, to - from + 1);
                int oldCount = hunk.Count(op => op.Kind != '+'), newCount = hunk.Count(op => op.Kind != '-');
                // diff -u numbers an empty side by the line before it.
                int oldStart = oldCount == 0 ? hunk[0].Old : hunk.First(op => op.Kind != '+').Old;
                int newStart = newCount == 0 ? hunk[0].New : hunk.First(op => op.Kind != '-').New;
                builder.Append("@@ -").Append(Range(oldStart, oldCount)).Append(" +").Append(Range(newStart, newCount)).Append(" @@\n");
                foreach (var op in hunk) builder.Append(op.Kind).Append(op.Text).Append('\n');
            }
            return builder.ToString();
        }

        private static string Range(int start, int count) => count == 1 ? start.ToString() : start + "," + count;

        private static string[] Lines(JObject item, string name, string at)
        {
            var value = item[name];
            if (value == null || value.Type == JTokenType.Null) return Array.Empty<string>();
            if (!(value is JArray array) || array.Count == 0 || array.Any(line => line.Type != JTokenType.String))
                throw new BridgeException("InvalidRequest", at + "." + name + " must be a nonempty array of line texts.");
            var lines = array.Values<string>().ToArray();
            for (int i = 0; i < lines.Length; i++) RequireOneLine(lines[i], at + "." + name + "[" + i + "]");
            return lines;
        }

        private static void RequireOneLine(string text, string at)
        {
            if (text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0)
                throw new BridgeException("InvalidRequest", at + " must be one line without a line break; insert further lines with insertBefore or insertAfter.");
            if (text.Length > MaxLineLength) throw new BridgeException("InvalidRequest", at + " exceeds " + MaxLineLength + " characters.");
        }

        private static string Quote(string text) => "\"" + (text.Length > 200 ? text.Substring(0, 200) + "..." : text) + "\"";
    }
}
