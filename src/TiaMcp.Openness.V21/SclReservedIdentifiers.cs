#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using static TiaMcp.Openness.V21.EngineeringSources;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Offline pre-flight of source_upsert (SCL) and type_source_upsert, run at prepare time before any target is read and before
    /// the project changes (a source_upsert patch has only generated the block's source by then).
    /// TIA's generate-from-source fails when a declared name is an SCL reserved identifier written unquoted. On 8 December 2026
    /// a UDT member <c>Counter</c> did that: the change went to recovery_required, its external source stayed in the project,
    /// and TIA had to be restarted. Quoting the name (<c>"Counter"</c>) is the fix.
    /// The word lists hold what TIA V21 refused natively in each position, not the whole keyword table of the help, and every
    /// probed word is decided here as TIA decided it (docs/verification/scl-reserved-words-20261208.md).
    /// </summary>
    internal static class SclReservedIdentifiers
    {
        internal const int MaxReported = 20;

        // TIA V21.0 Upd3 refused each of these unquoted as a member or variable name, in every declaration section probed, as a
        // DB start value and as a TYPE or block name (scripts/probe_scl_reserved_words.py, fixtures/scl-reserved-words/refused.json). Keywords are
        // case-insensitive in SCL. Among them are common member names: Name, Time, Date, Timer, Counter, Type, Version, Title.
        private static readonly HashSet<string> Words = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ANY", "ARRAY", "AT", "AUTHOR", "BEGIN", "BLOCK_DB", "BLOCK_FB", "BLOCK_FC", "BLOCK_SDB", "BOOL", "BYTE",
            "CHAR", "CODE_VERSION1", "COMM_BLOCK", "CONSTANT", "COUNTER", "DATA_BLOCK", "DATE", "DATE_AND_TIME", "DB",
            "DB_SPECIFIC", "DINT", "DT", "DWORD", "END_CONST", "END_DATA_BLOCK", "END_FUNCTION", "END_FUNCTION_BLOCK",
            "END_NAMESPACE", "END_ORGANIZATION_BLOCK", "END_STRUCT", "END_SYSTEM_FUNCTION", "END_SYSTEM_FUNCTION_BLOCK",
            "END_TYPE", "END_VAR", "FALSE", "FAMILY", "FB", "FC", "FUNCTION", "FUNCTION_BLOCK", "INT", "KNOW_HOW_PROTECT",
            "LINT", "LREAL", "LWORD", "NAME", "NAMESPACE", "NETWORK", "NON_RETAIN", "NULL", "OB", "OF",
            "ORGANIZATION_BLOCK", "POINTER", "READ_ONLY", "REAL", "REF", "REF_TO", "RETAIN", "S5TIME", "SDB", "SFC", "SINT",
            "STANDARD", "STRING", "STRUCT", "SYSTEM_FUNCTION", "SYSTEM_FUNCTION_BLOCK", "THIS", "TIME", "TIMER",
            "TIME_OF_DAY", "TITLE", "TOD", "TRUE", "TYPE", "UDINT", "UINT", "ULINT", "UNLINKED", "USINT", "VAR",
            "VAR_INPUT", "VAR_IN_OUT", "VAR_OUTPUT", "VAR_TEMP", "VERSION", "VOID", "WCHAR", "WORD", "WSTRING",
        };
        // FB1, FB10: a function block number is refused like the words above (FC1, DB1 and the other numbers are not).
        private static readonly Regex WordPattern = new Regex("^FB[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Refused besides as the unquoted name of a TYPE or block: STL instructions and status bits, some math functions and the
        // address identifiers of the international mnemonics. TIA reads them as something else in that position.
        private static readonly HashSet<string> NameWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "A", "ABS", "ACOS", "AD", "AR1", "AR2", "ASIN", "ATAN", "AW", "B", "BR", "C", "CALL", "CONST", "COS", "D",
            "DBB", "DBD", "DBLG", "DBNO", "DBW", "DBX", "DI", "DIB", "DID", "DILG", "DINO", "DIW", "DIX", "I", "IB", "ID",
            "IW", "L", "LB", "LD", "LN", "LW", "M", "MB", "MD", "MOD", "MW", "NOP", "NOT", "O", "ON", "OS", "OV", "P",
            "PIB", "PID", "PIW", "PQB", "PQD", "PQW", "Q", "QB", "QD", "QW", "R", "S", "SFB", "SIN", "SQRT", "STW", "T",
            "TAN", "TRUNC", "UDT", "UO", "W", "X",
        };
        // Addresses and block numbers, refused as the unquoted name of a TYPE or block: MW0, IW10, T1, C0, DB10, DIW0, PIB0, OB1,
        // SFC1, UDT1. German mnemonics (EB0, AW0, Z1) were accepted: the probe project used the international ones.
        private static readonly Regex NamePattern = new Regex("^(?:(?:[IQML]|PI|PQ|DB|DI)[BWD]?|[TC]|FC|OB|SFB|SFC|SDB|UDT)[0-9]+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Each declaration accepts its own kind's number as its name (TIA creates the object of that number): TYPE UDT1,
        // FUNCTION FC1, FUNCTION_BLOCK FB10, DATA_BLOCK DB1, ORGANIZATION_BLOCK OB1.
        private static readonly Dictionary<string, Regex> OwnNumber = new Dictionary<string, Regex>(StringComparer.OrdinalIgnoreCase)
        {
            ["TYPE"] = Number("UDT"), ["FUNCTION"] = Number("FC"), ["FUNCTION_BLOCK"] = Number("FB"), ["DATA_BLOCK"] = Number("DB"),
            ["ORGANIZATION_BLOCK"] = Number("OB"),
        };
        // Exceptions TIA made for one declaration kind: TITLE is refused only as a FUNCTION name, a FUNCTION_BLOCK may be called FB,
        // OB or SFB, and an ORGANIZATION_BLOCK may not be called PRIORITY.
        private static readonly HashSet<string> FunctionBlockAccepts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FB", "OB", "SFB" };
        // A DB start value's first segment is refused for the member words and these.
        private static readonly HashSet<string> StartValueWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CONST", "SFB", "UDT" };
        private static readonly Regex StartValuePattern = new Regex("^(?:SFB|UDT)[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static Regex Number(string prefix) => new Regex("^" + prefix + "[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Openers of a declaration section: after them, and after each ';' inside them, a declaration starts with its name.
        private static readonly HashSet<string> SectionOpeners = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_TEMP", "VAR_STAT" };
        // Words between a section opener and the first name (VAR CONSTANT, VAR RETAIN, VAR DB_SPECIFIC ...).
        private static readonly HashSet<string> SectionModifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CONSTANT", "RETAIN", "NON_RETAIN", "DB_SPECIFIC" };
        private static readonly HashSet<string> DeclarationStarts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "TYPE", "FUNCTION", "FUNCTION_BLOCK", "DATA_BLOCK", "ORGANIZATION_BLOCK" };
        // Header properties between a declaration's name and its first section (AUTHOR : Me). Their value is a header text, not
        // a name or keyword: TIA V21 accepted AUTHOR : Var, FAMILY : Type, NAME : Struct and AUTHOR : Counter, FAMILY : Timer,
        // NAME : Begin. TITLE = <text> is skipped by LexSource.
        private static readonly HashSet<string> HeaderAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "AUTHOR", "FAMILY", "NAME", "VERSION" };

        /// <summary>Refused as a declared member or variable name.</summary>
        internal static bool IsReserved(string word) => Words.Contains(word) || WordPattern.IsMatch(word);

        /// <summary>Refused as the first segment of a DB start value (Name := 5; Name.a := 5; Name[1] := 5).</summary>
        internal static bool IsReservedStartValue(string word) => IsReserved(word) || StartValueWords.Contains(word) || StartValuePattern.IsMatch(word);

        /// <summary>Refused as the unquoted name of a declaration (TYPE, FUNCTION, FUNCTION_BLOCK, DATA_BLOCK, ORGANIZATION_BLOCK).</summary>
        internal static bool IsReservedName(string declaration, string word)
        {
            if (OwnNumber.TryGetValue(declaration, out var own) && own.IsMatch(word)) return false;
            if (Is(word, "TITLE")) return Is(declaration, "FUNCTION");
            if (Is(declaration, "FUNCTION_BLOCK") && FunctionBlockAccepts.Contains(word)) return false;
            if (Is(declaration, "ORGANIZATION_BLOCK") && Is(word, "PRIORITY")) return true;
            return IsReserved(word) || NameWords.Contains(word) || NamePattern.IsMatch(word);
        }

        internal sealed class Hit
        {
            internal int Line;
            internal string Word;
            internal string Position;
            internal string Quoted => "\"" + Word + "\"";
        }

        /// <summary>Every unquoted reserved identifier in a declared-name position, in source order.</summary>
        internal static List<Hit> Find(string source)
        {
            var tokens = LexSource(source).ToArray();
            var lines = LineStarts(source);
            var hits = new List<Hit>();
            // Open STRUCT levels and VAR sections; a declared name can only appear while one is open.
            var sections = new Stack<string>();
            // Between a DATA_BLOCK's BEGIN and its END_DATA_BLOCK: start values, "name := value;".
            bool dataBlock = false, startValues = false;
            // After a declaration's name, until its first section or BEGIN: the header (AUTHOR, FAMILY, NAME, VERSION).
            bool header = false;
            // Inside ( ), [ ] or { }: initial values ([TRUE, FALSE, TRUE]), array bounds and attributes declare no name.
            int depth = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.Kind == SourceTokenKind.Punctuation)
                {
                    if (token.Text == "(" || token.Text == "[" || token.Text == "{") depth++;
                    else if ((token.Text == ")" || token.Text == "]" || token.Text == "}") && depth > 0) depth--;
                    continue;
                }
                if (token.Kind != SourceTokenKind.Word) continue;
                string text = token.Text;
                // #name and a.name are references; TIA accepts reserved words there (#Counter, #s.Counter).
                if (i > 0 && IsPunctuation(tokens[i - 1], "#", ".")) continue;
                // AUTHOR : Var, FAMILY : Type: a header value is skipped with its property and colon.
                if (header && depth == 0 && HeaderAttributes.Contains(text) && i + 2 < tokens.Length && IsPunctuation(tokens[i + 1], ":") && !IsAssignment(tokens, i + 1))
                {
                    i += 2;
                    continue;
                }
                // Name positions come first: a member may be called Type or Begin, which are structure words elsewhere.
                // A start value's first segment: Name := 5; Name.a := 5; Name[1] := 5 (s.Name := 5 is accepted).
                if (depth == 0 && startValues && (Is(tokens[i - 1], "BEGIN") || IsPunctuation(tokens[i - 1], ";"))
                    && (IsAssignment(tokens, i + 1) || i + 1 < tokens.Length && IsPunctuation(tokens[i + 1], ".", "[")))
                {
                    if (IsReservedStartValue(text)) hits.Add(new Hit { Line = LineOf(lines, token.Start), Word = text, Position = "DB start value" });
                    continue;
                }
                if (depth == 0 && sections.Count > 0 && StartsDeclaration(tokens, i) && NameEnds(tokens, i))
                {
                    if (IsReserved(text)) hits.Add(new Hit { Line = LineOf(lines, token.Start), Word = text, Position = sections.Peek() == "STRUCT" ? "member" : "variable" });
                    continue;
                }
                if (DeclarationStarts.Contains(text))
                {
                    sections.Clear();
                    depth = 0;
                    dataBlock = Is(text, "DATA_BLOCK");
                    startValues = false;
                    header = true;
                    // TYPE Counter / FUNCTION_BLOCK Counter: the declaration's own name, when written unquoted.
                    if (i + 1 < tokens.Length && tokens[i + 1].Kind == SourceTokenKind.Word)
                    {
                        i++;
                        if (IsReservedName(text, tokens[i].Text))
                            hits.Add(new Hit { Line = LineOf(lines, tokens[i].Start), Word = tokens[i].Text, Position = Is(text, "TYPE") ? "type name" : "block name" });
                    }
                    continue;
                }
                if (Is(text, "BEGIN")) { sections.Clear(); depth = 0; startValues = dataBlock; header = false; continue; }
                if (Is(text, "END_DATA_BLOCK")) { dataBlock = startValues = header = false; continue; }
                if (depth > 0 || startValues) continue;
                if (SectionOpeners.Contains(text)) { sections.Push("VAR"); header = false; continue; }
                if (Is(text, "STRUCT")) { sections.Push("STRUCT"); header = false; continue; }
                if ((Is(text, "END_VAR") || Is(text, "END_STRUCT")) && sections.Count > 0) sections.Pop();
            }
            return hits;
        }

        private static bool Is(string text, string keyword) => string.Equals(text, keyword, StringComparison.OrdinalIgnoreCase);
        private static bool Is(SourceToken token, string keyword) => token.Kind == SourceTokenKind.Word && Is(token.Text, keyword);
        private static bool IsPunctuation(SourceToken token, params string[] texts) => token.Kind == SourceTokenKind.Punctuation && texts.Contains(token.Text);
        private static bool IsAssignment(SourceToken[] tokens, int i) => i + 1 < tokens.Length && IsPunctuation(tokens[i], ":") && IsPunctuation(tokens[i + 1], "=");

        /// <summary>Refuses the source with SclReservedIdentifier when Find reports anything.</summary>
        internal static void Refuse(string source)
        {
            var hits = Find(source);
            if (hits.Count == 0) return;
            var first = hits[0];
            string message = hits.Count == 1
                ? "Line " + first.Line + ": " + first.Word + " is a reserved SCL identifier, and TIA cannot generate a source that declares it unquoted. Write " + first.Quoted + " instead (references such as #" + first.Word + " stay as they are). Nothing was changed."
                : hits.Count + " declared names are reserved SCL identifiers written unquoted, and TIA cannot generate the source: "
                    + string.Join(", ", hits.Take(5).Select(h => "line " + h.Line + " " + h.Word + " -> " + h.Quoted)) + (hits.Count > 5 ? ", ..." : "")
                    + ". Quote each one (references such as #" + first.Word + " stay as they are). Nothing was changed.";
            throw new BridgeException("SclReservedIdentifier", message, new JObject
            {
                ["identifiers"] = new JArray(hits.Take(MaxReported).Select(h => new JObject { ["line"] = h.Line, ["word"] = h.Word, ["quoted"] = h.Quoted, ["position"] = h.Position })),
                ["count"] = hits.Count,
                ["truncated"] = hits.Count > MaxReported,
            });
        }

        // The name opens a declaration: it follows a section opener or modifier, STRUCT, ';' or ',' (a name list).
        private static bool StartsDeclaration(SourceToken[] tokens, int i)
        {
            if (i == 0) return false;
            var previous = tokens[i - 1];
            if (previous.Kind == SourceTokenKind.Punctuation) return previous.Text == ";" || previous.Text == ",";
            return previous.Kind == SourceTokenKind.Word && (SectionOpeners.Contains(previous.Text) || SectionModifiers.Contains(previous.Text)
                || string.Equals(previous.Text, "STRUCT", StringComparison.OrdinalIgnoreCase));
        }

        // ...and ends where a declaration name ends: at ':' (not ':=') or ',', after an optional { attribute } block.
        private static bool NameEnds(SourceToken[] tokens, int i)
        {
            int next = i + 1;
            if (next < tokens.Length && tokens[next].Kind == SourceTokenKind.Punctuation && tokens[next].Text == "{")
            {
                while (next < tokens.Length && !(tokens[next].Kind == SourceTokenKind.Punctuation && tokens[next].Text == "}")) next++;
                next++;
            }
            if (next >= tokens.Length || tokens[next].Kind != SourceTokenKind.Punctuation) return false;
            if (tokens[next].Text == ",") return true;
            return tokens[next].Text == ":" && !(next + 1 < tokens.Length && tokens[next + 1].Kind == SourceTokenKind.Punctuation && tokens[next + 1].Text == "=");
        }

        private static List<int> LineStarts(string source)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] == '\n') starts.Add(i + 1);
                else if (source[i] == '\r' && (i + 1 >= source.Length || source[i + 1] != '\n')) starts.Add(i + 1);
            }
            return starts;
        }

        private static int LineOf(List<int> starts, int index)
        {
            int found = starts.BinarySearch(index);
            return (found >= 0 ? found : ~found - 1) + 1;
        }
    }
}
