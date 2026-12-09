using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Drives.Import;

/// <summary>Shared text rules of the drive parameter import parsers: encoding detection, quoted CSV records, parameter names and value
/// normalization. Pure: no file system, no Openness.</summary>
public static partial class DriveImportText
{
    /// <summary>UTF-8 with or without BOM, UTF-16 with BOM; any other byte sequence that is not valid UTF-8 is read as code page 1252.</summary>
    public static string Decode(byte[] bytes, out string encoding)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) { encoding = "utf-8-bom"; return Strict(new UTF8Encoding(false, true), bytes, 3, "UTF-8"); }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) { encoding = "utf-16le-bom"; return Strict(new UnicodeEncoding(false, false, true), bytes, 2, "UTF-16LE"); }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) { encoding = "utf-16be-bom"; return Strict(new UnicodeEncoding(true, false, true), bytes, 2, "UTF-16BE"); }
        try { encoding = "utf-8"; return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            encoding = "windows-1252";
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    private static string Strict(Encoding encoding, byte[] bytes, int skip, string label)
    {
        try { return encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException) { throw new BridgeException("DriveImportMalformed", "The file starts with a " + label + " byte order mark but is not valid " + label + "."); }
    }

    /// <summary>One CSV record: its physical start line (1-based) and its fields; <paramref name="Error"/> names why a tolerant line could not be split.</summary>
    public sealed record CsvRecord(int Line, IReadOnlyList<string> Fields, string? Error = null)
    {
        public bool Blank => Fields.All(text => text.Trim().Length == 0);
        public string Field(int index) => index < Fields.Count ? Fields[index] : "";
    }

    /// <summary>RFC 4180 records with the given separator: quoted fields may hold separators, doubled quotes and line breaks; CRLF, LF and CR end
    /// a record. An unterminated quote is malformed.</summary>
    public static IEnumerable<CsvRecord> Records(string text, char separator)
    {
        int line = 1, i = 0;
        while (i < text.Length)
        {
            int start = line; var fields = new List<string>(); var field = new StringBuilder(); bool quoted = false, wasQuoted = false;
            while (true)
            {
                if (i >= text.Length)
                {
                    if (quoted) throw new BridgeException("DriveImportMalformed", "Line " + start.ToString(CultureInfo.InvariantCulture) + " opens a quoted field that is never closed.");
                    fields.Add(field.ToString()); break;
                }
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                        quoted = false; i++; continue;
                    }
                    if (c == '\r' || c == '\n') { line++; if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { field.Append('\r'); i++; } }
                    field.Append(c); i++; continue;
                }
                if (c == '"' && field.ToString().Trim().Length == 0 && !wasQuoted) { quoted = wasQuoted = true; field.Clear(); i++; continue; }
                if (c == separator) { fields.Add(field.ToString()); field.Clear(); wasQuoted = false; i++; continue; }
                if (c == '\r' || c == '\n')
                {
                    fields.Add(field.ToString());
                    i += c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1; line++;
                    break;
                }
                field.Append(c); i++;
            }
            yield return new CsvRecord(start, fields);
        }
    }

    /// <summary>The physical lines of the text (CRLF, LF or CR), 1-based.</summary>
    public static IEnumerable<(int Line, string Text)> Lines(string text)
    {
        int line = 1, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            yield return (line++, text[start..i]);
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        if (start < text.Length) yield return (line, text[start..]);
    }

    /// <summary>One record per physical line, for TIA Portal V21 parameter-view and user-defined-list CSV files, which quote every data field but
    /// do not double quotes inside a field (<c>"[12] Operation - RFG frozen, set "RFG start" = "1""</c>). A quoted field ends at the first quote
    /// that is followed by the line end, or by the separator and then a quote, the line end or an unquoted field without quotes; any other quote is text. A line whose quoted
    /// field never ends that way carries an <see cref="CsvRecord.Error"/> instead of fields.</summary>
    public static IEnumerable<CsvRecord> TolerantRecords(string text, char separator)
    {
        foreach (var (line, content) in Lines(text)) yield return TolerantRecord(line, content, separator);
    }

    public static CsvRecord TolerantRecord(int line, string content, char separator)
    {
        var fields = new List<string>(); int i = 0;
        while (true)
        {
            if (i < content.Length && content[i] == '"')
            {
                int close = -1;
                for (int q = content.IndexOf('"', i + 1); q >= 0; q = content.IndexOf('"', q + 1))
                {
                    if (q + 1 == content.Length) { close = q; break; }
                    if (content[q + 1] != separator) continue;
                    if (q + 2 == content.Length || content[q + 2] == '"') { close = q; break; }
                    // A quoted field followed by an unquoted one: that next field holds no quote.
                    int next = content.IndexOf(separator, q + 2);
                    if (content.AsSpan(q + 2, (next < 0 ? content.Length : next) - q - 2).IndexOf('"') < 0) { close = q; break; }
                }
                if (close < 0)
                    return new CsvRecord(line, [], "Line " + line.ToString(CultureInfo.InvariantCulture) + " opens a quoted field at character " + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        " that never ends before a separator or the line end.");
                fields.Add(content[(i + 1)..close]);
                i = close + 1;
            }
            else
            {
                int end = content.IndexOf(separator, i);
                if (end < 0) { fields.Add(content[i..]); break; }
                fields.Add(content[i..end]); i = end;
            }
            if (i >= content.Length) break;
            i++; // the separator
            if (i == content.Length) { fields.Add(""); break; }
        }
        return new CsvRecord(line, fields);
    }

    /// <summary>The separator (';', ',' or tab, in that order) whose first non-blank record satisfies <paramref name="header"/>.</summary>
    public static char? DetectSeparator(string text, Func<CsvRecord, bool> header, int skipRecords = 0)
    {
        foreach (char separator in new[] { ';', ',', '\t' })
        {
            try
            {
                var first = Records(text, separator).Where(record => !record.Blank).Skip(skipRecords).FirstOrDefault();
                if (first is not null && header(first)) return separator;
            }
            catch (BridgeException) { }
        }
        return null;
    }

    /// <summary>A parameter name: p or r, number, optional [index] and optional .bit; or null.</summary>
    public sealed record ParameterName(char Kind, int Number, int? Index, int? Bit)
    {
        public string Text => Kind + Number.ToString(CultureInfo.InvariantCulture)
            + (Index is int index ? "[" + index.ToString(CultureInfo.InvariantCulture) + "]" : "")
            + (Bit is int bit ? "." + bit.ToString(CultureInfo.InvariantCulture) : "");
    }

    [GeneratedRegex(@"^\s*(?<kind>[pPrR]?)\s*(?<number>\d{1,6})(?:\s*\[\s*(?<index>\d{1,6})\s*\])?(?:\.(?<bit>\d{1,2}))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>Parses p1234, r2, 1234 (a p parameter), p1234[5], p1234.3 and p1234[5].3; anything else is null.</summary>
    public static ParameterName? Name(string text, bool bareNumberIsP)
    {
        var match = NamePattern().Match(text);
        if (!match.Success) return null;
        string kind = match.Groups["kind"].Value.ToLowerInvariant();
        if (kind.Length == 0 && !bareNumberIsP) return null;
        if (!int.TryParse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return null;
        int? index = match.Groups["index"].Success ? int.Parse(match.Groups["index"].Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;
        int? bit = match.Groups["bit"].Success ? int.Parse(match.Groups["bit"].Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;
        if (bit is > 31) return null;
        return new ParameterName(kind.Length == 0 ? 'p' : kind[0], number, index, bit);
    }

    [GeneratedRegex(@"^(?:(?<drive>[^:]{1,128}):\s*)?(?<source>[pPrRcC]\d{1,6}(?:\[\d{1,6}\])?(?:\.\d{1,2})?)$", RegexOptions.CultureInvariant)]
    private static partial Regex BicoPattern();
    [GeneratedRegex(@"^[+-]?\d+,\d+(?:[eE][+-]?\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalComma();
    [GeneratedRegex(@"^[0-9A-Fa-f]{1,16}[hH]$", RegexOptions.CultureInvariant)]
    private static partial Regex Hex();
    [GeneratedRegex(@"^[+-]?\d{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex Integer();
    [GeneratedRegex(@"^[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Decimal();

    /// <summary>A BICO source written as text ("drive: p1234", "r722.0", "DO1: r2090.3"), or null.</summary>
    public static string? Bico(string value)
    {
        var match = BicoPattern().Match(value.Trim());
        return match.Success ? match.Value : null;
    }

    /// <summary>The normalized value text and its kind (integer, decimal or text). A decimal comma becomes a point; with
    /// <paramref name="hexSuffix"/> a trailing-H hex value becomes its decimal value. Grouping separators are not interpreted.</summary>
    public static (string Text, string Kind, string? Normalization) Value(string raw, bool hexSuffix)
    {
        string text = raw.Trim();
        if (hexSuffix && Hex().IsMatch(text))
        {
            ulong parsed = ulong.Parse(text[..^1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return (parsed.ToString(CultureInfo.InvariantCulture), "integer", "hexSuffix");
        }
        string? normalization = null;
        if (DecimalComma().IsMatch(text)) { text = text.Replace(',', '.'); normalization = "decimalComma"; }
        if (Integer().IsMatch(text)) return (text, "integer", normalization);
        if (Decimal().IsMatch(text)) return (text, "decimal", normalization);
        return (text, "text", normalization);
    }
}
