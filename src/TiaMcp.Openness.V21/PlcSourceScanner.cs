#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Model
{
    /// <summary>Lexical scan of generated SCL and STL/AWL block sources for global symbol paths: a quoted root ("DB", "Tag",
    /// "FC") with its member chain (.member, ."quoted member", [index]). Comments (//, (* *), /* */), string literals ('...'
    /// with $ escapes), { } attribute and pragma blocks, typed literals (T#5s, 16#FF), the free text after REGION and TITLE =,
    /// locals (#name, #"name") and members of locals are never references. Only the code between BEGIN and END_FUNCTION,
    /// END_FUNCTION_BLOCK or END_ORGANIZATION_BLOCK is read, so declarations and the block's own name are not references.
    /// Index expressions are scanned too: "DB".arr["Idx".i] holds two references. Nothing is resolved here.</summary>
    internal static class PlcSourceScanner
    {
        internal sealed class Segment
        {
            internal string Name;
            internal bool Quoted;
            /// <summary>Token span in the source, quotes included.</summary>
            internal int NameStart, NameEnd;
            /// <summary>Raw index text after this segment ("[...]", several brackets kept together), or null.</summary>
            internal string Index;
            internal int IndexStart = -1, IndexEnd = -1;
        }

        internal sealed class Reference
        {
            internal readonly List<Segment> Segments = new List<Segment>();
            internal int Start, End, Line, Column;
            /// <summary>A root followed by "(": a block or instance call.</summary>
            internal bool Call;
            /// <summary>False when whitespace separates parts of the path ("DB" . member); such a reference is reported but never rewritten.</summary>
            internal bool Clean = true;
            /// <summary>A trailing bit/byte/word slice such as %X3, excluded from the member path.</summary>
            internal string Slice;
            internal string Text;
            internal string[] Names => Segments.Select(s => s.Name).ToArray();
            internal string Key => PlcPath.Format(Names);
            internal bool Indexed => Segments.Any(s => s.Index != null);
        }

        private static readonly HashSet<string> BodyEnds = new HashSet<string>(new[] { "END_FUNCTION", "END_FUNCTION_BLOCK", "END_ORGANIZATION_BLOCK" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>Global references of a generated block source, in source order (an index's nested references follow their outer
        /// reference). With <paramref name="wholeTextIsCode"/> the whole text is read as code, e.g. a compiler message.</summary>
        internal static List<Reference> Scan(string source, bool wholeTextIsCode = false)
        {
            var result = new List<Reference>();
            if (string.IsNullOrEmpty(source)) return result;
            ScanRange(source, 0, source.Length, wholeTextIsCode, true, result, 0);
            var lines = LineStarts(source);
            foreach (var reference in result)
            {
                int line = Array.BinarySearch(lines, reference.Start);
                if (line < 0) line = ~line - 1;
                reference.Line = line + 1;
                reference.Column = reference.Start - lines[line] + 1;
            }
            return result.OrderBy(r => r.Start).ToList();
        }

        internal static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
            return starts.ToArray();
        }

        private static void ScanRange(string s, int from, int to, bool code, bool trackBody, List<Reference> output, int depth)
        {
            if (depth > 32) return;
            int i = from;
            while (i < to)
            {
                char c = s[i];
                char next = i + 1 < to ? s[i + 1] : '\0';
                if (c == '/' && next == '/') { i = EndOfLine(s, i, to); continue; }
                if (c == '(' && next == '*') { i = Close(s, i + 2, to, "*)"); continue; }
                if (c == '/' && next == '*') { i = Close(s, i + 2, to, "*/"); continue; }
                if (c == '\'') { i = SkipString(s, i, to); continue; }
                if (c == '{') { i = SkipPragma(s, i, to); continue; }
                if (c == '"')
                {
                    if (code && IsRootPosition(s, i, from))
                    {
                        var reference = ReadPath(s, i, to);
                        if (reference != null)
                        {
                            output.Add(reference);
                            foreach (var segment in reference.Segments.Where(x => x.Index != null))
                                ScanRange(s, segment.IndexStart, segment.IndexEnd, true, false, output, depth + 1);
                            i = reference.End;
                            continue;
                        }
                    }
                    i = SkipQuoted(s, i, to);
                    continue;
                }
                if (c == '#')
                {
                    // A local (#name or #"name"); its member chain is handled by the '.' rule below.
                    i++;
                    if (i < to && s[i] == '"') i = SkipQuoted(s, i, to);
                    else while (i < to && IsIdentChar(s[i])) i++;
                    continue;
                }
                if (c == '.')
                {
                    // A member of something that is not a global root (a local, a call result): never a root itself.
                    // Its name is consumed here, so a member called Title or Region is never read as a keyword.
                    i++;
                    while (i < to && IsSpace(s[i])) i++;
                    if (i < to && s[i] == '"') i = SkipQuoted(s, i, to);
                    else while (i < to && IsIdentChar(s[i])) i++;
                    continue;
                }
                if (char.IsDigit(c) && (i == from || !IsIdentChar(s[i - 1])))
                {
                    // Numbers and based literals (16#FF, 2#1010_1010, 1.5E3).
                    while (i < to && (IsIdentChar(s[i]) || s[i] == '#')) i++;
                    continue;
                }
                if (IsIdentStart(c) && (i == from || !IsIdentChar(s[i - 1])))
                {
                    int e = i;
                    while (e < to && IsIdentChar(s[e])) e++;
                    string word = s.Substring(i, e - i);
                    if (e < to && s[e] == '#') { i = SkipTypedLiteral(s, e + 1, to); continue; }
                    if (trackBody && !code && word.Equals("BEGIN", StringComparison.OrdinalIgnoreCase)) code = true;
                    else if (trackBody && code && BodyEnds.Contains(word)) code = false;
                    else if (code && AtLineStart(s, i, from) && (word.Equals("REGION", StringComparison.OrdinalIgnoreCase)
                        || word.Equals("TITLE", StringComparison.OrdinalIgnoreCase) && NextNonSpace(s, e, to) == '='))
                    {
                        // Free text to the end of the line: a region name or network title may hold ' or ".
                        i = EndOfLine(s, e, to);
                        continue;
                    }
                    i = e;
                    continue;
                }
                i++;
            }
        }

        private static Reference ReadPath(string s, int start, int to)
        {
            var root = ReadQuoted(s, start, to);
            if (root == null) return null;
            var reference = new Reference { Start = start };
            reference.Segments.Add(root);
            int p = root.NameEnd;
            while (p < to)
            {
                int q = p;
                while (q < to && IsSpace(s[q])) q++;
                bool spaced = q > p;
                if (q < to && s[q] == '[')
                {
                    int close = MatchBracket(s, q, to);
                    if (close < 0) break;
                    var last = reference.Segments[reference.Segments.Count - 1];
                    if (spaced || last.Index != null && q != last.IndexEnd) reference.Clean = false;
                    if (last.Index == null) last.IndexStart = q;
                    last.IndexEnd = close + 1;
                    last.Index = s.Substring(last.IndexStart, last.IndexEnd - last.IndexStart);
                    p = close + 1;
                    continue;
                }
                if (q < to && s[q] == '.')
                {
                    int m = q + 1;
                    while (m < to && IsSpace(s[m])) m++;
                    bool spacedAfter = m > q + 1;
                    Segment segment = null;
                    if (m < to && s[m] == '"') segment = ReadQuoted(s, m, to);
                    else if (m < to && IsIdentStart(s[m]))
                    {
                        int e = m;
                        while (e < to && IsIdentChar(s[e])) e++;
                        segment = new Segment { Name = s.Substring(m, e - m), NameStart = m, NameEnd = e };
                    }
                    else if (m < to && s[m] == '%')
                    {
                        int e = m + 1;
                        while (e < to && char.IsLetter(s[e])) e++;
                        while (e < to && char.IsDigit(s[e])) e++;
                        if (spaced || spacedAfter) reference.Clean = false;
                        reference.Slice = s.Substring(m, e - m);
                        p = e;
                        break;
                    }
                    if (segment == null) break;
                    if (spaced || spacedAfter) reference.Clean = false;
                    reference.Segments.Add(segment);
                    p = segment.NameEnd;
                    continue;
                }
                break;
            }
            reference.End = p;
            int k = p;
            while (k < to && IsSpace(s[k])) k++;
            reference.Call = k < to && s[k] == '(' && reference.Segments.Count == 1 && reference.Segments[0].Index == null;
            reference.Text = s.Substring(reference.Start, reference.End - reference.Start);
            return reference;
        }

        /// <summary>A "quoted" identifier token, or null when it is empty or not closed on its line.</summary>
        private static Segment ReadQuoted(string s, int start, int to)
        {
            int e = start + 1;
            while (e < to && s[e] != '"' && s[e] != '\n' && s[e] != '\r') e++;
            if (e >= to || s[e] != '"' || e == start + 1) return null;
            return new Segment { Name = s.Substring(start + 1, e - start - 1), Quoted = true, NameStart = start, NameEnd = e + 1 };
        }

        /// <summary>The closing ']' of the bracket at <paramref name="open"/>, honoring nesting, strings, quoted names and comments.</summary>
        private static int MatchBracket(string s, int open, int to)
        {
            int depth = 0, i = open;
            while (i < to)
            {
                char c = s[i];
                char next = i + 1 < to ? s[i + 1] : '\0';
                if (c == '/' && next == '/') { i = EndOfLine(s, i, to); continue; }
                if (c == '(' && next == '*') { i = Close(s, i + 2, to, "*)"); continue; }
                if (c == '/' && next == '*') { i = Close(s, i + 2, to, "*/"); continue; }
                if (c == '\'') { i = SkipString(s, i, to); continue; }
                if (c == '"') { i = SkipQuoted(s, i, to); continue; }
                if (c == '[') depth++;
                else if (c == ']' && --depth == 0) return i;
                else if (c == ';') return -1;
                i++;
            }
            return -1;
        }

        private static bool IsRootPosition(string s, int i, int from)
        {
            if (i > from && s[i - 1] == '#') return false;
            int p = i - 1;
            while (p >= from && IsSpace(s[p])) p--;
            return p < from || s[p] != '.';
        }

        private static int SkipQuoted(string s, int i, int to)
        {
            int e = i + 1;
            while (e < to && s[e] != '"' && s[e] != '\n') e++;
            return e < to && s[e] == '"' ? e + 1 : e;
        }

        /// <summary>A '...' literal; $ escapes the next character ($', $$, $N, $0A ...).</summary>
        private static int SkipString(string s, int i, int to)
        {
            int e = i + 1;
            while (e < to)
            {
                if (s[e] == '$') { e += 2; continue; }
                if (s[e] == '\'') return e + 1;
                e++;
            }
            return to;
        }

        private static int SkipPragma(string s, int i, int to)
        {
            int e = i + 1;
            while (e < to && s[e] != '}')
            {
                if (s[e] == '\'') { e = SkipString(s, e, to); continue; }
                e++;
            }
            return Math.Min(to, e + 1);
        }

        private static int SkipTypedLiteral(string s, int i, int to)
        {
            if (i < to && s[i] == '\'') return i;
            while (i < to && (IsIdentChar(s[i]) || s[i] == '.' || s[i] == ':' || s[i] == '-' || s[i] == '+')) i++;
            return i;
        }

        private static int Close(string s, int i, int to, string terminator)
        {
            int e = s.IndexOf(terminator, i, to - i, StringComparison.Ordinal);
            return e < 0 ? to : e + terminator.Length;
        }

        private static int EndOfLine(string s, int i, int to)
        {
            int e = s.IndexOf('\n', i, to - i);
            return e < 0 ? to : e + 1;
        }

        private static char NextNonSpace(string s, int i, int to)
        {
            while (i < to && (s[i] == ' ' || s[i] == '\t')) i++;
            return i < to ? s[i] : '\0';
        }

        /// <summary>Only blanks precede position <paramref name="i"/> on its line (REGION and TITLE start a statement line).</summary>
        private static bool AtLineStart(string s, int i, int from)
        {
            int p = i - 1;
            while (p >= from && (s[p] == ' ' || s[p] == '\t')) p--;
            return p < from || s[p] == '\n' || s[p] == '\r';
        }

        private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';
        internal static bool IsIdentStart(char c) => c == '_' || char.IsLetter(c);
        internal static bool IsIdentChar(char c) => c == '_' || char.IsLetterOrDigit(c);
    }

    /// <summary>The text form of a global symbol path: the root always quoted, members plain when they are simple identifiers and
    /// quoted otherwise, indices left out ("DB9900_GLOBAL".BASIC.arr.xJogMode). Index expressions are kept per occurrence.</summary>
    internal static class PlcPath
    {
        private static readonly Regex Simple = new Regex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

        internal static string Format(IEnumerable<string> names)
        {
            var text = new StringBuilder();
            bool first = true;
            foreach (string name in names)
            {
                if (!first) text.Append('.');
                text.Append(first ? Quote(name) : Member(name));
                first = false;
            }
            return text.ToString();
        }

        internal static string Quote(string name) => "\"" + name + "\"";
        internal static string Member(string name) => Simple.IsMatch(name) ? name : Quote(name);

        /// <summary>The names of a path written as in SCL without indices or slices ("DB".a."b c"); null when the text is not exactly one such path.</summary>
        internal static string[] Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) return null;
            string trimmed = text.Trim();
            var found = PlcSourceScanner.Scan(trimmed, true);
            if (found.Count != 1) return null;
            var reference = found[0];
            if (reference.Start != 0 || reference.End != trimmed.Length || reference.Indexed || reference.Slice != null || !reference.Clean) return null;
            return reference.Names;
        }
    }
}
