using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;
using TiaMcp.Core.Drives.Import;

/// <summary>#359: golden-file checks of the drive parameter export parsers (fixtures/drive-parameter-import, synthetic files written for this
/// repository), the read-only target pre-check against synthetic drive_observe answers and the drive_parameter_set hand-off. No Siemens software.
/// Set TIA_MCP_UPDATE_GOLDEN=1 to rewrite the expected previews after a reviewed change.</summary>
internal static class ImportTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "drive-parameter-import");

    internal static void Run(string parent)
    {
        string root = Path.Combine(parent, "parameter-import"); Directory.CreateDirectory(root);
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        void Reject(Action action, string message, string code, string? text = null)
        {
            try { action(); }
            catch (BridgeException e) when (e.Code == code && (text is null || e.Message.Contains(text, StringComparison.Ordinal))) { Check(true, message); return; }
            catch (BridgeException e) { throw new InvalidOperationException("Expected " + code + " for " + message + ", got " + e.Code + ": " + e.Message); }
            throw new InvalidOperationException("Expected refusal: " + message);
        }
        byte[] File(string name) => System.IO.File.ReadAllBytes(Path.Combine(Fixtures, name));
        ImportParse Parse(string name, string format = DriveParameterImport.Auto, string? source = null, string? reference = null) =>
            DriveParameterImport.ParseExport(File(name), format, new ImportSelection(source, reference));
        Dictionary<string, string> Values(ImportParse p) => p.Rows.ToDictionary(r => r.Name, r => r.Value);
        string[] Categories(ImportParse p, string name) => p.Skipped.Where(s => s.Name == name).Select(s => s.Category).ToArray();

        // Golden previews: every row and skip of each fixture, compared byte-for-byte with the checked-in expectation.
        bool update = Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1";
        string expectedDirectory = Path.Combine(Fixtures, "expected");
        void Golden(JsonObject preview, string expected)
        {
            string text = preview.ToJsonString(new JsonSerializerOptions(BridgeProtocol.Json) { WriteIndented = true }) + "\n";
            if (update)
            {
                string repository = Path.Combine(Repository(), "fixtures", "drive-parameter-import", "expected"); Directory.CreateDirectory(repository);
                System.IO.File.WriteAllText(Path.Combine(repository, expected), text, new UTF8Encoding(false));
                Check(true, "Golden preview rewritten: " + expected); return;
            }
            string path = Path.Combine(expectedDirectory, expected);
            Check(System.IO.File.Exists(path) && JsonNode.DeepEquals(JsonNode.Parse(System.IO.File.ReadAllText(path)), JsonNode.Parse(text)), "Golden preview matches: " + expected);
        }
        foreach (var (file, format, source, reference, expected) in new (string, string, string?, string?, string)[]
        {
            ("compare-drives-two-axes.csv", "auto", "Axis_A", null, "compare-drives-two-axes.Axis_A.json"),
            ("compare-drives-two-axes.csv", "compareDrivesCsv", null, "Axis_Ref", "compare-drives-two-axes.Axis_Ref.json"),
            ("compare-drives-single-axis.csv", "auto", null, null, "compare-drives-single-axis.json"),
            ("compare-drives-cp1252.csv", "auto", null, null, "compare-drives-cp1252.json"),
            ("starter-export.csv", "auto", "SERVO_02", null, "starter-export.SERVO_02.json"),
            ("starter-english.csv", "starterCsv", null, null, "starter-english.json"),
            ("user-defined-list.json", "auto", null, null, "user-defined-list.json"),
            ("user-defined-list.zip", "userDefinedListJson", null, null, "user-defined-list.zip.json"),
            ("user-defined-list-two-drive-objects.json", "auto", "SERVO_03", null, "user-defined-list-two-drive-objects.SERVO_03.json"),
            ("v21-user-defined-list.en.csv", "auto", null, null, "v21-user-defined-list.en.json"),
            ("v21-user-defined-list.de.csv", "userDefinedListCsv", null, null, "v21-user-defined-list.de.json"),
            ("v21-parameter-view.en.csv", "auto", null, null, "v21-parameter-view.en.json"),
            ("v21-parameter-view-compare.en.csv", "auto", null, null, "v21-parameter-view-compare.en.json"),
            ("v21-parameter-view-compare.de.csv", "parameterViewCsv", null, null, "v21-parameter-view-compare.de.json"),
        })
        {
            byte[] bytes = File(file);
            var parse = DriveParameterImport.ParseExport(bytes, format, new ImportSelection(source, reference));
            Golden(DriveParameterImport.Preview(parse, Source(file, bytes), 0, DriveParameterImport.MaxPageItems), expected);
        }

        // 1. Compare Drives CSV: two compared drives plus a reference column.
        Reject(() => Parse("compare-drives-two-axes.csv"), "Several value columns without a selection are ambiguous", "DriveImportAxisAmbiguous", "Axis_A");
        Reject(() => Parse("compare-drives-two-axes.csv", source: "Axis_C"), "An unknown drive column is refused with the available ones", "DriveImportAxisNotFound", "value 'Axis_B'");
        Reject(() => Parse("compare-drives-two-axes.csv", source: "Axis_Ref"), "A reference column is not selectable as a value column", "DriveImportAxisNotFound");
        Reject(() => Parse("compare-drives-two-axes.csv", source: "Axis_A", reference: "Axis_Ref"), "Value and reference selection together are refused", "InvalidRequest");
        var compare = Parse("compare-drives-two-axes.csv", source: "Axis_A");
        Check(compare.Format == "compareDrivesCsv" && compare.Encoding == "utf-8-bom" && compare.Separator == ";" && compare.Axes.Count == 3, "Compare Drives CSV: UTF-8 BOM, ';' and three axes (reference, two drives)");
        var values = Values(compare);
        Check(values["p1120[0]"] == "12.5" && compare.Rows.Single(r => r.Name == "p1120[0]").Normalization == "decimalComma", "German decimal comma becomes a point and is recorded");
        Check(compare.Rows.Single(r => r.Name == "p1120[0]").Unit == "s" && compare.Rows.Single(r => r.Name == "p1082[0]").Unit == "rpm", "Per-axis Unit (<drive>) columns are captured");
        Check(values["p1082[0]"] == "1450.5", "A quoted field with an embedded separator and doubled quotes keeps its columns");
        Check(values["p2103[0].1"] == "1" && compare.Rows.Single(r => r.Name == "p2103[0].1").Parameter is { Number: 2103, Index: 0, Bit: 1 }, "A bit row keeps number, index and bit");
        Check(values["p1001[0]"] == "-1.5E+02" && compare.Rows.Single(r => r.Name == "p1001[0]").ValueKind == "decimal", "Exponent with decimal comma stays a decimal");
        Check(Categories(compare, "r2").SequenceEqual(["readOnlyParameter"]), "r rows are skipped as readOnlyParameter");
        Check(Categories(compare, "p1121[0]").SequenceEqual(["outsideSelectedAxis"]), "A value only in another drive's column is outsideSelectedAxis");
        Check(Categories(compare, "p1135[0]").SequenceEqual(["emptyValue"]), "An empty value in every column is emptyValue");
        Check(Categories(compare, "p840[0]").SequenceEqual(["bicoReference"]) && compare.Skipped.Single(s => s.Name == "p840[0]").Detail.Contains("Axis_A: r2090.0", StringComparison.Ordinal), "BICO text is skipped with its source");
        Check(Categories(compare, "XYZ").SequenceEqual(["unrecognizedName"]), "A non-parameter Number is unrecognizedName");
        Check(compare.Skipped.Count(s => s.Category == "headerRow") == 2, "A group heading row and a repeated header are headerRow");
        Check(values["p1080[0]"] == "15" && Categories(compare, "p1080[0]").SequenceEqual(["duplicate"]), "An identical repeat keeps the first row and reports the second");
        Check(!values.ContainsKey("p1800[0]") && Categories(compare, "p1800[0]").SequenceEqual(["duplicateConflict", "duplicateConflict"]), "Conflicting repeats import neither value and report both rows");
        Check(compare.DataRows == compare.Rows.Count + compare.Skipped.Count, "Every data row is either imported or skipped with a reason");
        var referenceParse = Parse("compare-drives-two-axes.csv", reference: "Axis_Ref");
        Check(Values(referenceParse)["p1121[0]"] == "10" && Values(referenceParse)["p1120[0]"] == "10.000" && referenceParse.Rows.Single(r => r.Name == "p1120[0]").Unit == "s",
            "referenceDriveName imports the Reference value column with its Reference unit");
        // CRLF, LF and CR line ends give the same rows.
        string crlf = Encoding.UTF8.GetString(File("compare-drives-two-axes.csv"));
        foreach (var (label, newline) in new[] { ("LF", "\n"), ("CR", "\r") })
        {
            var other = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(crlf.Replace("\r\n", newline)), "auto", new ImportSelection("Axis_A"));
            Check(other.Rows.Select(r => r.Name + "=" + r.Value + "@" + r.SourceRow).SequenceEqual(compare.Rows.Select(r => r.Name + "=" + r.Value + "@" + r.SourceRow)), label + " line ends give the same rows and line numbers");
        }
        var multiline = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number;Parameter text;Value (D)\n1120[0];\"two\nlines\";4\n1121[0];x;5\n"), "auto", new());
        Check(multiline.Rows.Select(r => r.SourceRow).SequenceEqual([2, 4]), "A quoted line break stays in its field and later rows keep their physical line");
        var single = Parse("compare-drives-single-axis.csv");
        Check(single.Separator == "," && single.Encoding == "utf-8" && single.Axes.Count == 1 && Values(single)["p1120[0]"] == "2.5" && Values(single)["p1001[0]"] == "100" && single.BlankLines == 1,
            "UTF-8 without BOM, ',' with quoted decimal commas, an explicit p prefix and a blank line");
        var cp1252 = Parse("compare-drives-cp1252.csv");
        Check(cp1252.Encoding == "windows-1252" && cp1252.Rows.Single(r => r.Name == "p605[0]").Unit == "°C" && Values(cp1252)["p1120[0]"] == "12.5", "Invalid UTF-8 falls back to code page 1252");
        var utf16 = DriveParameterImport.ParseExport([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Number;Parameter text;Value (D)\r\n1120[0];x;3\r\n")], "auto", new());
        Check(utf16.Encoding == "utf-16le-bom" && Values(utf16)["p1120[0]"] == "3", "UTF-16 with BOM is read");
        Reject(() => DriveParameterImport.ParseExport([0xEF, 0xBB, 0xBF, 0xC3, 0x28], "auto", new()), "A UTF-8 BOM with invalid UTF-8 is malformed", "DriveImportMalformed");

        // 2. STARTER/SCOUT CSV.
        Reject(() => Parse("starter-export.csv"), "Two STARTER drive objects need a selection", "DriveImportAxisAmbiguous", "SERVO_03");
        var starter = Parse("starter-export.csv", source: "SERVO_02");
        Check(starter.Format == "starterCsv" && starter.StarterMarker && starter.Separator == ";", "The CF_EXP_DRVGRID_SYMBOL marker line is detected and skipped");
        Check(Values(starter)["p2038"] == "16" && starter.Rows.Single(r => r.Name == "p2038").Normalization == "hexSuffix", "Trailing-H hex becomes decimal");
        Check(Values(starter)["p1120[0]"] == "10.5" && starter.Rows.Single(r => r.Name == "p1120[0]").Unit == "s" && starter.Rows.Single(r => r.Name == "p1082[0]").Unit == "1/min", "Einheit columns are captured per drive object");
        Check(Categories(starter, "p840[0]").SequenceEqual(["bicoReference"]) && starter.Skipped.Single(s => s.Name == "p840[0]").Value == "SERVO_02: r722.0", "'drive: r722.0' is BICO text");
        Check(Values(starter)["p2079.3"] == "1" && Categories(starter, "r2").SequenceEqual(["readOnlyParameter"]) && Categories(starter, "1234").SequenceEqual(["unrecognizedName"]),
            "A bit name imports; r rows and names without p/r are skipped");
        var servo3 = Parse("starter-export.csv", source: "SERVO_03");
        Check(Values(servo3)["p2038"] == "255" && Categories(servo3, "p1082[0]").SequenceEqual(["outsideSelectedAxis"]), "The other drive object's column is selectable");
        var nativeStarter = Parse("native-g120c-starter.csv");
        Check(nativeStarter.Format == "starterCsv" && nativeStarter.Encoding == "windows-1252" && Values(nativeStarter) is { Count: 2 } ns && ns["p1003[0]"] == "100" && ns["p1004[0]"] == "-12.5"
            && Categories(nativeStarter, "p840[0]").SequenceEqual(["bicoReference"]) && Categories(nativeStarter, "r2").SequenceEqual(["readOnlyParameter"]), "The native STARTER fixture: code page 1252, hex and decimal comma, BICO and r rows skipped");
        var nativeTwo = Parse("native-g120c-compare-drives-two-drives.csv", source: "TiaMcpDrive2");
        Check(Values(nativeTwo) is { Count: 3 } n2 && n2["p1001[0]"] == "50" && n2["p1120[0]"] == "7.5" && n2["p1121[0]"] == "6.25" && Categories(nativeTwo, "p1002[0]").SequenceEqual(["outsideSelectedAxis"])
            && Values(Parse("native-g120c-compare-drives-two-drives.csv", source: "TiaMcpDrive")).Count == 4, "The native two-drive Compare Drives fixture gives each drive column its own rows");
        var english = Parse("starter-english.csv");
        Check(english.Format == "starterCsv" && !english.StarterMarker && Values(english)["p1121[0]"] == "10" && english.SelectedAxis.Name == "DRIVE_1", "English STARTER headers without the marker");
        Reject(() => Parse("starter-export.csv", "compareDrivesCsv"), "A STARTER file named as Compare Drives fails on the header rule", "DriveImportMalformed", "Number and Parameter text");

        // 2b. TIA Portal V21 CSV exports (scrubbed copies of genuine English and German UI exports; the parameter views are excerpts).
        var listEn = Parse("v21-user-defined-list.en.csv"); var listDe = Parse("v21-user-defined-list.de.csv");
        var listRows = new Dictionary<string, string> { ["p1001[0]"] = "123.500", ["p1002[0]"] = "-234.250", ["p1120[0]"] = "12.500", ["p1121[0]"] = "7.750", ["p1003[0]"] = "345.500" };
        foreach (var (label, list, locale, unit) in new[] { ("English", listEn, "en", "rpm"), ("German", listDe, "de", "1/min") })
            Check(list.Format == "userDefinedListCsv" && list.Encoding == "utf-8-bom" && list.Locale == locale && list.DeviceType == "G120C PN" && list.OrderNumber == "6SL3210-1KE21-3AF1"
                && list.FirmwareVersion == "4.7.14" && list.SelectedAxis.Name == "TiaMcpDriveItem" && list.Skipped.Count == 0 && Values(list).OrderBy(p => p.Key).SequenceEqual(listRows.OrderBy(p => p.Key))
                && list.Rows.Single(r => r.Name == "p1001[0]").Unit == unit && list.ContextParameters!.Select(c => c.Name + "=" + c.Value).SequenceEqual(["p100=0", "p505=1", "p595=1"]),
                "V21 user-defined list CSV, " + label + " UI: localized General Information, " + (locale == "de" ? "decimal comma" : "decimal point") + ", the same five rows and the unit-system context");
        Check(listDe.Rows.All(r => r.Normalization == "decimalComma") && listEn.Rows.All(r => r.Normalization is null), "Only the German list normalizes a decimal comma");
        var viewEn = Parse("v21-parameter-view-compare.en.csv"); var viewDe = Parse("v21-parameter-view-compare.de.csv"); var viewPlain = Parse("v21-parameter-view.en.csv");
        Check(viewEn.Format == "parameterViewCsv" && viewEn.Locale == "en" && viewDe.Locale == "de" && viewPlain.Locale == "en" && viewEn.OrderNumber == "6SL3210-1KE21-3AF1" && viewEn.DeviceType == "G120C PN"
            && viewEn.SelectedAxis.Name == "TiaMcpDriveItem" && viewEn.SelectedAxis.UnitColumn == "DefaultValueUnit" && viewPlain.SelectedAxis.UnitColumn == "Unit", "V21 parameter view CSV: device preamble, locale and unit column with and without compare");
        foreach (var view in new[] { viewEn, viewDe, viewPlain })
        {
            var vv = Values(view);
            Check(listRows.All(p => vv[p.Key] == p.Value) && vv["p1082[0]"] == "1500.000" && vv["p10"] == "1" && vv["p15"] == "7" && vv["p756[0]"] == "4" && view.Rows.Single(r => r.Name == "p10").Normalization == "enumText"
                && vv["p133[0]"] == "0" && vv["p612[0]"] == "514" && Categories(view, "p612[0].1").SequenceEqual(["bitOfImportedWord"]) && Categories(view, "p133[0].0").SequenceEqual(["bitOfImportedWord"])
                && Categories(view, "r2").SequenceEqual(["readOnlyParameter"]) && Categories(view, "p43").SequenceEqual(["bicoReference"]) && Categories(view, "p2253[0]").SequenceEqual(["bicoReference"])
                && Categories(view, "p730").SequenceEqual(["bicoReference"]) && Categories(view, "p771[0]").SequenceEqual(["bicoReference"]) && Categories(view, "p756").SequenceEqual(["emptyValue"])
                && view.DataRows == view.Rows.Count + view.Skipped.Count && view.Skipped.All(s => s.Category != "malformedRow"),
                "Parameter view (" + view.Locale + (view.SelectedAxis.UnitColumn == "Unit" ? "" : ", compared") + "): Value only, enum text and hex words import, bits of an imported word, r, BICO and empty rows skip with a reason");
        }
        Check(viewEn.Rows.Single(r => r.Name == "p1120[0]").Value == "12.500" && viewDe.Skipped.All(s => s.Value != "10,000") && viewEn.Rows.All(r => r.RawValue != "10.000"), "The compared file imports Value, never DefaultValue");
        var r2 = DriveImportText.TolerantRecord(1, "\"r2\",\"Drive operating display\",\"[12] Operation - RFG frozen, set \"RFG start\" = \"1\"\",\"equal\",\"x\",\"\",", ',');
        Check(r2.Error is null && r2.Fields.Count == 7 && r2.Field(2) == "[12] Operation - RFG frozen, set \"RFG start\" = \"1\"" && r2.Field(3) == "equal" && r2.Field(6) == "", "Undoubled quotes inside a quoted V21 field stay text");
        Check(DriveImportText.TolerantRecord(1, "\"p1\",5,\"x\"", ',').Fields.SequenceEqual(["p1", "5", "x"]), "A quoted field followed by an unquoted one splits");
        string viewHeader = "Project,Device,Type,Order number,Firmware version,\r\nP,D,G120C PN,6SL3210-1KE21-3AF1,4.7.14,\r\n\r\nNumber,Label,Value,Unit,\r\n";
        var ambiguous = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(viewHeader + "\"p1001[0]\",\"a\",\"1,500\",\"rpm\",\r\n\"p1002[0]\",\"b\",\"broken\r\n\"p1003[0]\",\"c\",\"2\",\"rpm\",\"extra\",\r\n"), "auto", new());
        Check(Categories(ambiguous, "p1001[0]").SequenceEqual(["ambiguousNumber"]) && ambiguous.Skipped.Single(s => s.Name == "p1001[0]").Detail.Contains("comma may group thousands", StringComparison.Ordinal)
            && ambiguous.Skipped.Count(s => s.Category == "malformedRow") == 2 && ambiguous.Rows.Count == 0, "An English comma number is ambiguous; an unclosed quote and extra fields are malformed rows");
        var germanPoint = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(viewHeader.Replace("Project,Device,Type,Order number,Firmware version", "Projekt,Gerät,Typ,Artikelnummer,Firmware-Version") + "\"p1001[0]\",\"a\",\"1.500\",\"1/min\",\r\n"), "auto", new());
        Check(germanPoint.Locale == "de" && Categories(germanPoint, "p1001[0]").SequenceEqual(["ambiguousNumber"]), "A German point number is ambiguous");
        var noLocale = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number,Label,Value,Unit,\r\n\"p1001[0]\",\"a\",\"1.5\",\"rpm\",\r\n\"p1002[0]\",\"b\",\"7\",\"rpm\",\r\n"), "auto", new());
        Check(noLocale.Locale is null && Categories(noLocale, "p1001[0]").SequenceEqual(["ambiguousNumber"]) && Values(noLocale)["p1002[0]"] == "7", "Without a preamble only integers import");
        var lone = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(viewHeader + "\"p133[0].1\",\"a\",\" 1=Yes\",\"\",\r\n"), "auto", new());
        Check(Values(lone)["p133[0].1"] == "1" && lone.Rows.Single().Normalization == "bitText", "A bit row without its word imports its bit value");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("///*****CheckSum (Not to be modified)*****\r\n0x0\r\nNumber,Label,Value,Unit,\r\n"), "auto", new()), "A user-defined list CSV without General Information is malformed", "DriveImportMalformed", "General Information");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("///*****CheckSum (Not to be modified)*****\r\n///*****General Information starts*****\r\nFile attributes,User defined parameter list\r\n///*****General Information ends*****\r\n\r\nNumber,Label,Unit,\r\n"), "auto", new()),
            "A user-defined list saved without values is refused with that reason", "DriveImportMalformed", "save the list with values");
        // The raw genuine exports are kept outside the repository; with TIA_MCP_GENUINE_EXPORTS set, their full files must parse the same way.
        if (Environment.GetEnvironmentVariable("TIA_MCP_GENUINE_EXPORTS") is { Length: > 0 } genuine)
            foreach (var (name, format) in new[] { ("UserDefinedList.csv", "userDefinedListCsv"), ("UserDefinedList.de.csv", "userDefinedListCsv"), ("param-view.csv", "parameterViewCsv"),
                ("param-view-compare.csv", "parameterViewCsv"), ("param-view-compare.de.csv", "parameterViewCsv") })
            {
                string path = Path.Combine(genuine, name);
                if (!System.IO.File.Exists(path)) continue;
                var full = DriveParameterImport.ParseExport(System.IO.File.ReadAllBytes(path), "auto", new());
                var fv = Values(full);
                Check(full.Format == format && listRows.All(p => fv[p.Key] == p.Value) && full.Skipped.All(s => s.Category is not ("malformedRow" or "ambiguousNumber" or "unrecognizedName"))
                    && full.DataRows == full.Rows.Count + full.Skipped.Count, "Genuine export " + name + ": " + full.Rows.Count + " rows, " + full.Skipped.Count + " skipped ("
                    + string.Join(", ", full.Skipped.GroupBy(s => s.Category).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count())) + "), none malformed or ambiguous");
            }
        Reject(() => Parse("v21-user-defined-list.en.csv", source: "TiaMcpDrive"), "A V21 CSV's one column is named after its device", "DriveImportAxisNotFound", "TiaMcpDriveItem");
        Reject(() => Parse("v21-parameter-view.en.csv", "compareDrivesCsv"), "A parameter view named as Compare Drives fails on the header rule", "DriveImportMalformed", "Number and Parameter text");

        // 3. User-defined list JSON and ZIP.
        var udl = Parse("user-defined-list.json");
        Check(udl.Format == "userDefinedListJson" && udl.DeviceType == "SINAMICS G120C PN" && udl.FirmwareVersion == "V4.7.14" && udl.DoClass == "SERVO", "DeviceType, FirmwareVersion and DOClass are reported");
        Check(Values(udl) is { Count: 4 } v && v["p1120[0]"] == "12.5" && v["p1120[1]"] == "11" && v["p2000"] == "1500.0" && v["p2079.3"] == "1", "Names are rebuilt as p<Number>[<Index>].<Bit>");
        Check(Categories(udl, "p1120").SequenceEqual(["rootRow"]) && Categories(udl, "p1121[0]").SequenceEqual(["emptyValue"]) && Categories(udl, "p840[0]").SequenceEqual(["bicoReference"])
            && udl.Skipped.Any(s => s.Category == "unrecognizedName" && s.Name == "px12"), "Root rows of indexed parameters, empty values, BICO text and non-numeric numbers are skipped");
        var zip = Parse("user-defined-list.zip");
        Check(zip.ZipEntry == "UserDefinedList.json" && zip.Rows.Select(r => r.Name + "=" + r.Value).SequenceEqual(udl.Rows.Select(r => r.Name + "=" + r.Value)), "The ZIP variant parses like its JSON");
        Reject(() => Parse("user-defined-list-two-entries.zip"), "A ZIP with two UserDefinedList.json entries is refused", "DriveImportZipShape", "2 entries");
        Reject(() => Parse("user-defined-list-wrong-name.zip"), "A ZIP whose entry has another name is refused", "DriveImportZipShape", "'List.json'");
        Reject(() => Parse("user-defined-list.zip", "starterCsv"), "A ZIP is only a user-defined list", "DriveImportMalformed");
        Reject(() => Parse("user-defined-list-two-drive-objects.json"), "Two drive objects need a selection", "DriveImportAxisAmbiguous", "SERVO_02");
        var servo03 = Parse("user-defined-list-two-drive-objects.json", source: "SERVO_03");
        Check(Values(servo03)["p1121[0]"] == "5.25" && servo03.Rows.Count == 2 && servo03.Skipped.Single().Category == "outsideSelectedAxis", "A numeric UserDefinedValue imports; the other drive object's rows are reported");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("{\"UserDefinedLists\": [ {\"Body\": 3} ]}"), "auto", new()), "A list without a Body array is malformed", "DriveImportMalformed", "Body");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("{\"Lists\": []}"), "auto", new()), "JSON without UserDefinedLists is malformed", "DriveImportMalformed");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("{\"UserDefinedLists\": ["), "auto", new()), "Truncated JSON is malformed", "DriveImportMalformed");

        // 5. Caps, empty and header-only files, unknown formats.
        Reject(() => DriveParameterImport.ParseExport(new byte[DriveImportLimits.MaxBytes + 1], "auto", new()), "More than 8 MiB is refused", "DriveImportTooLarge");
        Reject(() => DriveParameterImport.ParseExport([], "auto", new()), "An empty file is refused", "DriveImportMalformed", "empty");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(" \r\n\r\n"), "auto", new()), "A whitespace-only file is refused", "DriveImportMalformed", "empty");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("a;b;c\n1;2;3\n"), "auto", new()), "An unknown CSV shape is refused", "DriveImportFormatUnknown");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number;Parameter text;Value (D)\n1;\"open\n"), "auto", new()), "An unterminated quote is malformed", "DriveImportMalformed", "never closed");
        Reject(() => DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number;Parameter text;Notes\n1;x;y\n"), "auto", new()), "A Compare Drives header without value columns is malformed", "DriveImportMalformed", "no value column");
        Reject(() => DriveParameterImport.ParseExport(File("compare-drives-single-axis.csv"), "xml", new()), "Unknown format names are refused", "InvalidRequest");
        var headerOnly = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number;Parameter text;Value (D);Unit (D)\r\n"), "auto", new());
        var headerPreview = DriveParameterImport.Preview(headerOnly, Source("h.csv", [1]), 0, 10);
        Check(headerOnly.Rows.Count == 0 && headerOnly.Skipped.Count == 0 && headerPreview["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "noRows"), "A header-only file parses to no rows with a noRows warning");
        var extra = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes("Number;Parameter text;Value (D)\n1120[0];x;3;surplus\n1121[0];y;4;\n"), "auto", new());
        Check(Categories(extra, "1120[0]").SequenceEqual(["malformedRow"]) && Values(extra)["p1121[0]"] == "4", "Content beyond the header columns is malformedRow; an empty trailing field is not");
        var big = new StringBuilder("Number;Parameter text;Value (D)\n");
        for (int i = 0; i <= DriveImportLimits.MaxRows; i++) big.Append(i % 60000).Append("[").Append(i / 60000).Append("];t;").Append(i).Append('\n');
        var capped = DriveParameterImport.ParseExport(Encoding.UTF8.GetBytes(big.ToString()), "auto", new());
        Check(capped.Truncated && capped.TruncatedAtRow == DriveImportLimits.MaxRows + 2 && capped.DataRows == DriveImportLimits.MaxRows && capped.Rows.Count == DriveImportLimits.MaxRows,
            "Row cap: 100000 data rows are read and truncated names the first unread line");
        var cappedPreview = DriveParameterImport.Preview(capped, Source("big.csv", [1]), 99_990, 500);
        Check((bool)cappedPreview["truncated"]! && cappedPreview["rows"]!.AsArray().Count == 10 && cappedPreview["nextOffset"] is null && cappedPreview["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "truncated"),
            "A truncated parse says so and pages to its end");

        // Paging and the digest.
        byte[] two = File("compare-drives-two-axes.csv");
        var page = DriveParameterImport.Preview(compare, Source("two.csv", two), 0, 2);
        Check(page["rows"]!.AsArray().Count == 2 && page["skipped"]!.AsArray().Count == 2 && (int)page["nextOffset"]! == 2 && (int)page["totalSkipped"]! == compare.Skipped.Count, "offset/maxItems page rows and skips together");
        Reject(() => DriveParameterImport.Preview(compare, Source("two.csv", two), 0, 501), "maxItems is bounded", "InvalidRequest");
        Reject(() => DriveParameterImport.Preview(compare, Source("two.csv", two), 100, 10), "An offset past both lists is refused", "InvalidRequest");
        Check(DriveParameterImport.Digest(compare, "a") == DriveParameterImport.Digest(Parse("compare-drives-two-axes.csv", source: "Axis_A"), "a")
            && DriveParameterImport.Digest(compare, "a") != DriveParameterImport.Digest(Parse("compare-drives-two-axes.csv", source: "Axis_B"), "a"), "The digest is stable and binds the selected column");

        // Target pre-check and hand-off against a synthetic drive_observe drive object.
        var observed = Target();
        var rows = new List<ImportedRow>
        {
            Row("p1120[0]", "12.5", "decimal"), Row("p1121[0]", "10", "integer"), Row("p2000", "abc", "text"), Row("p1300[0]", "2.0", "decimal"), Row("p1300[1]", "2.5", "decimal"),
            Row("p1082[0]", "99999", "integer"), Row("p971", "1", "integer"), Row("p2079.3", "1", "integer"), Row("p1001", "5", "integer"), Row("p9999", "1", "integer"), Row("p840[0]", "1", "integer"),
            Row("p1003[0]", "4294967296", "integer"), Row("p1010[0]", "1", "integer")
        };
        var assessment = DriveParameterImportTarget.Assess(rows, observed, compare);
        string Status(string name) => (string)assessment["rows"]!.AsArray().OfType<JsonObject>().Single(r => (string?)r["name"] == name)["status"]!;
        string Reason(string name) => (string)assessment["rows"]!.AsArray().OfType<JsonObject>().Single(r => (string?)r["name"] == name)["reason"]!;
        Check(Status("p1120[0]") == "ready" && Status("p1300[0]") == "ready" && Status("p1010[0]") == "ready", "Convertible writable rows within limits are ready");
        Check(Status("p1121[0]") == "unchanged", "A value equal to the current readback text is unchanged");
        Check(Status("p2000") == "typeMismatch" && Status("p1300[1]") == "typeMismatch" && Status("p1003[0]") == "typeMismatch", "Text for a float, a fraction for an integer and an out-of-range integer are typeMismatch");
        Check(Status("p1082[0]") == "outsideLimits" && Reason("p1082[0]").Contains("maximum 21000", StringComparison.Ordinal), "A value above the declared maximum is outsideLimits");
        Check(Status("p971") == "notWritable" && Reason("p971").Contains("dedicated", StringComparison.Ordinal) && Status("p840[0]") == "notWritable", "Protected numbers and BICO sinks follow drive_observe's write-candidate rule");
        Check(Status("p2079.3") == "notFound" && Reason("p2079.3").Contains("whole value of p2079", StringComparison.Ordinal), "A bit row whose parent exists says to set the whole value");
        Check(Status("p1001") == "notFound" && Reason("p1001").Contains("indexed names", StringComparison.Ordinal) && Status("p9999") == "notFound", "An unindexed name of an indexed parameter and an unknown number are notFound");
        Check(assessment["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "firmwareDiffers") == false, "Compare Drives CSV carries no firmware, so nothing is compared");
        var udlAssessment = DriveParameterImportTarget.Assess(udl.Rows, observed, udl);
        Check(udlAssessment["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "firmwareDiffers") && udlAssessment["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "deviceTypeDiffers"),
            "File firmware and device type that differ from the target are warnings, never identity");
        var handoff = DriveParameterImportTarget.Handoff(rows, assessment);
        var payload = handoff["changePrepare"]!["payload"]!.AsObject();
        var parameters = payload["parameters"]!.AsArray().OfType<JsonObject>().ToArray();
        Check((bool)handoff["complete"]! && (string?)handoff["changePrepare"]!["kind"] == "drive_parameter_set" && (string?)payload["hardwarePath"] == "/projects/P/devices/D/items/D" && (int)payload["driveObjectIndex"]! == 0 && payload["driveObjectNumber"] is null,
            "The hand-off names the kind, hardware path and the handle drive_observe reported");
        Check(parameters.Select(p => (string)p["name"]!).SequenceEqual(["p1120[0]", "p1300[0]", "p1010[0]"]) && handoff["excluded"]!.AsArray().Count == rows.Count - 3, "Only ready rows enter the payload; every other row is excluded with its status");
        Check(parameters.All(p => p.Count == 3 && p["expected"] is JsonObject && p["value"] is JsonValue) && parameters.Select(p => (string)p["name"]!).Distinct().Count() == parameters.Length,
            "Each row has exactly name, expected and value, as drive_parameter_set requires, without duplicates");
        Check(JsonNode.DeepEquals(parameters[0]["expected"], observed["parameters"]![0]!["value"]) && parameters[0]["value"]!.GetValueKind() == JsonValueKind.Number && parameters[0]["value"]!.ToJsonString() == "12.5",
            "expected is the observed value; a float value is a JSON number");
        Check(parameters[1]["value"]!.ToJsonString() == "2" && parameters[2]["value"]!.GetValueKind() == JsonValueKind.True, "An integral parameter takes \"2.0\" as the integer 2; a Boolean takes 1 as true");
        var skeleton = DriveParameterImportTarget.Handoff(compare.Rows, null);
        Check(!(bool)skeleton["complete"]! && skeleton["changePrepare"]!["payload"]!["parameters"]!.AsArray().All(p => p!["expected"] is null) && skeleton["missing"]!.AsArray().Count == 3
            && skeleton["changePrepare"]!["payload"]!["parameters"]![0]!["value"]!.ToJsonString() == "12.5", "Without a target the hand-off is a skeleton with inferred values and lists what is missing");
        Reject(() => DriveParameterImportTarget.Handoff(Enumerable.Range(0, 201).Select(i => Row("p" + i, "1", "integer")).ToList(), null), "A hand-off is bounded by drive_parameter_set's 200 rows", "InvalidRequest");

        // drive_observe pages joined, the handle selected exactly, and nothing written by a whole preview run.
        var bridge = new FakeBridge(observed);
        var joined = DriveParameterImportTarget.Observe(bridge, "/projects/P/devices/D/items/D", null, null, 0, [1120, 1121], CancellationToken.None).GetAwaiter().GetResult();
        Check(joined["parameters"]!.AsArray().Count == observed["parameters"]!.AsArray().Count && bridge.Calls.Count == 3 && (int)bridge.Calls[1]["parameterOffset"]! == 5
            && (bool)bridge.Calls[0]["includeReadParameters"]! == false, "Every drive_observe parameter page is read and joined");
        Reject(() => DriveParameterImportTarget.Observe(new FakeBridge(observed), "/projects/P/devices/D/items/D", null, 1, null, [1120], CancellationToken.None).GetAwaiter().GetResult(),
            "A handle drive_observe does not report is refused", "DriveObjectNotFound", "driveObjectIndex 0");
        Reject(() => DriveParameterImportTarget.Observe(new FakeBridge(observed), "/projects/P/devices/Other", null, null, 0, [1120], CancellationToken.None).GetAwaiter().GetResult(),
            "A hardware path drive_observe does not list is refused", "DriveObjectNotFound");
        var uploads = new ArtifactUploadStore(root);
        string uploadRef = uploads.Upload(File("compare-drives-two-axes.csv"), "compare-drives-two-axes.csv");
        string Snapshot() => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => f + ":" + Convert.ToHexStringLower(SHA256.HashData(System.IO.File.ReadAllBytes(f)))));
        string before = Snapshot();
        var run = DriveParameterImportPreview.PreviewUpload(root, null, new DriveImportRequest(uploadRef, SourceDriveName: "Axis_A", Handoff: true, MaxItems: 200), CancellationToken.None).GetAwaiter().GetResult();
        Check(Snapshot() == before, "A preview run writes nothing to the artifact store");
        Check((string?)run["source"]!["sha256"] == Convert.ToHexStringLower(SHA256.HashData(File("compare-drives-two-axes.csv"))) && !(bool)run["targetChecked"]! && run["target"] is null
            && !(bool)run["nativeWrite"]! && !(bool)run["valuesValidated"]! && !(bool)run["handoff"]!["complete"]!, "Without a target nothing is claimed about the values");
        var targeted = DriveParameterImportPreview.PreviewUpload(root, new FakeBridge(observed), new DriveImportRequest(uploadRef, SourceDriveName: "Axis_A", HardwarePath: "/projects/P/devices/D/items/D", DriveObjectIndex: 0, Handoff: true),
            CancellationToken.None).GetAwaiter().GetResult();
        Check((bool)targeted["targetChecked"]! && (bool)targeted["handoff"]!["complete"]! && Snapshot() == before, "With a target the page is pre-checked read-only and the hand-off is complete");
        foreach (var (result, expected) in new[] { (run, "compare-drives-two-axes.Axis_A.skeleton.json"), (targeted, "compare-drives-two-axes.Axis_A.target.json") })
        {
            var copy = result.DeepClone().AsObject(); copy["source"]!["artifactRef"] = "upload:golden"; // the upload id is random
            Golden(copy, expected);
        }
        Reject(() => DriveParameterImportPreview.PreviewUpload(root, null, new DriveImportRequest(uploadRef, SourceDriveName: "Axis_A", Handoff: true, MaxItems: 201), CancellationToken.None).GetAwaiter().GetResult(),
            "A hand-off page is at most 200 rows", "InvalidRequest");
        Reject(() => DriveParameterImportPreview.PreviewUpload(root, null, new DriveImportRequest(uploadRef, DriveObjectIndex: 0), CancellationToken.None).GetAwaiter().GetResult(),
            "A handle without hardwarePath is refused", "InvalidRequest");
        Reject(() => DriveParameterImportPreview.PreviewUpload(root, null, new DriveImportRequest(uploadRef, SourceDriveName: "Axis_A", HardwarePath: "/x", DriveObjectNumber: 1, DriveObjectIndex: 0), CancellationToken.None).GetAwaiter().GetResult(),
            "Both handles are refused", "InvalidRequest");
        Reject(() => DriveParameterImportPreview.PreviewUpload(root, null, new DriveImportRequest("upload:0123"), CancellationToken.None).GetAwaiter().GetResult(), "An unknown upload is refused", "InvalidRequest");

        // Batch: several drive objects, each with its own column, checked read-only and handed off as one drive_parameter_set items batch.
        var second = Target(); second["hardwarePath"] = "/projects/P/devices/D2/items/D2";
        var pair = new FakeBridge(observed, second);
        DriveImportTarget To(string? column, string path, string? reference = null, int? number = null, int? index = 0) => new(column, reference, path, number, index, null);
        JsonObject Batch(IReadOnlyList<DriveImportTarget> targets, IBridgeClient? client, string reference = "", bool handoffOn = true, int offset = 0, string? topSource = null) =>
            DriveParameterImportPreview.PreviewUpload(root, client, new DriveImportRequest(reference.Length == 0 ? uploadRef : reference, SourceDriveName: topSource, Handoff: handoffOn, Offset: offset, Targets: targets),
                CancellationToken.None).GetAwaiter().GetResult();
        var batch = Batch([To("Axis_A", "/projects/P/devices/D/items/D"), To("Axis_B", "/projects/P/devices/D2/items/D2")], pair);
        var entries = batch["targets"]!.AsArray().OfType<JsonObject>().ToArray();
        var items = batch["handoff"]!["changePrepare"]!["payload"]!["items"]!.AsArray().OfType<JsonObject>().ToArray();
        Check((string?)batch["mode"] == "batch" && entries.Length == 2 && (string?)entries[0]["selectedAxis"]!["name"] == "Axis_A" && (string?)entries[1]["selectedAxis"]!["name"] == "Axis_B"
            && entries.All(e => (bool)e["targetChecked"]!) && Snapshot() == before, "A batch selects one column per target and pre-checks each drive object read-only");
        Check(items.Length == 2 && (string?)items[0]["hardwarePath"] == "/projects/P/devices/D/items/D" && (string?)items[1]["hardwarePath"] == "/projects/P/devices/D2/items/D2"
            && items.All(i => i.Count == 3 && (int)i["driveObjectIndex"]! == 0 && i["parameters"]!.AsArray().Count > 0) && (bool)batch["handoff"]!["complete"]!,
            "The hand-off is one drive_parameter_set payload with an item per drive object (hardwarePath, handle, parameters)");
        Check(items[1]["parameters"]!.AsArray().Any(r => (string?)r!["name"] == "p1120[0]" && decimal.Parse(r["value"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) == 8m)
            && batch["handoff"]!["excluded"]!.AsArray().Any(r => (int)r!["target"]! == 1 && (string?)r["name"] == "p1082[0]" && (string?)r["status"] == "unchanged"),
            "Each item carries its own column's values; excluded rows name their target");
        string sha = Convert.ToHexStringLower(SHA256.HashData(two));
        Check((string?)entries[0]["digest"] == DriveParameterImport.Digest(compare, sha) && (string?)entries[1]["digest"] == DriveParameterImport.Digest(Parse("compare-drives-two-axes.csv", source: "Axis_B"), sha)
            && (string?)batch["digest"] != (string?)entries[0]["digest"], "Each target reports the digest of its own column's parse; the batch digest binds all of them");
        var batchCopy = batch.DeepClone().AsObject(); batchCopy["source"]!["artifactRef"] = "upload:golden";
        Golden(batchCopy, "compare-drives-two-axes.batch.json");
        var same = Batch([To("Axis_A", "/projects/P/devices/D/items/D"), To("Axis_A", "/projects/P/devices/D2/items/D2")], pair);
        Check(same["handoff"]!["changePrepare"]!["payload"]!["items"]!.AsArray().Count == 2, "One column may be handed to several drive objects");
        var none = Batch([To("Axis_A", "/projects/P/devices/D/items/D"), To("Axis_A", "/projects/P/devices/D2/items/D2")], pair, handoffOn: false);
        Check(none["handoff"] is null && (string?)none["digest"] == (string?)same["digest"], "Without handoff the batch preview has no hand-off and the same digest");
        string allUnchanged = uploads.Upload(Encoding.UTF8.GetBytes("Number;Parameter text;Value (A);Value (B)\n1121[0];x;10;5\n"), "unchanged.csv");
        var partial = Batch([To("A", "/projects/P/devices/D/items/D"), To("B", "/projects/P/devices/D2/items/D2")], pair, allUnchanged);
        Check(partial["handoff"]!["changePrepare"]!["payload"]!["items"]!.AsArray().Count == 1 && partial["handoff"]!["targetsWithoutRows"]!.AsArray().Select(n => (int)n!).SequenceEqual([0])
            && partial["handoff"]!["itemTargets"]!.AsArray().Select(n => (int)n!).SequenceEqual([1]), "A target without a ready row is left out of the batch and listed");
        string noRows = uploads.Upload(Encoding.UTF8.GetBytes("Number;Parameter text;Value (A);Value (B)\n1121[0];x;;5\n"), "norows.csv");
        var empty = Batch([To("A", "/projects/P/devices/D/items/D"), To("B", "/projects/P/devices/D2/items/D2")], pair, noRows);
        Check(!(bool)empty["targets"]![0]!["targetChecked"]! && empty["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "targetNotChecked"), "A target whose column has no row is not read");
        Reject(() => Batch([To(null, "/projects/P/devices/D/items/D")], pair), "A batch target on a multi-column file needs its column", "DriveImportAxisAmbiguous", "targets[0]: ");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D"), To("Axis_C", "/projects/P/devices/D2/items/D2")], pair), "An unknown batch column names its target", "DriveImportAxisNotFound", "targets[1]: ");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D"), To("Axis_B", "/projects/P/devices/D/items/D")], pair), "The same drive object twice is refused", "InvalidRequest", "same drive object");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D", index: null)], pair), "A batch target needs a handle", "InvalidRequest", "exactly one");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D", number: 1)], pair), "A batch target with both handles is refused", "InvalidRequest", "exactly one");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D", reference: "Axis_Ref")], pair), "A batch target with both column selections is refused", "InvalidRequest", "not both");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D")], pair, topSource: "Axis_A"), "Single-target arguments beside targets are refused", "InvalidRequest", "inside each target");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D")], pair, offset: 1), "A batch does not page", "InvalidRequest", "offset");
        Reject(() => Batch([], pair), "An empty batch is refused", "InvalidRequest", "1..32");
        Reject(() => Batch([To("Axis_A", "/projects/P/devices/D/items/D")], null), "A batch pre-check needs the worker", "UnsupportedCapability");
        var wide = new StringBuilder("Number;Parameter text;Value (A)\n");
        for (int i = 0; i <= DriveParameterImportBatch.MaxTargetRows; i++) wide.Append(2000 + i).Append(";t;1\n");
        string wideRef = uploads.Upload(Encoding.UTF8.GetBytes(wide.ToString()), "wide.csv");
        Reject(() => Batch([To(null, "/projects/P/devices/D/items/D")], pair, wideRef), "A batch target over 500 imported rows is refused with the paging hint", "InvalidRequest", "offset paging");
        var many = Target(); many["hardwarePath"] = "/projects/P/devices/D3/items/D3";
        var manyRows = new StringBuilder("Number;Parameter text;Value (A)\n");
        for (int i = 0; i <= DriveParameterImportTarget.MaxHandoffRows; i++)
        {
            many["parameters"]!.AsArray().Add((JsonNode)new JsonObject { ["name"] = "p" + (3000 + i), ["number"] = 3000 + i, ["arrayIndex"] = -1, ["parentName"] = null, ["unit"] = null, ["access"] = "unknown",
                ["value"] = new JsonObject { ["kind"] = "scalar", ["type"] = "System.Single", ["text"] = "0" }, ["metadata"] = new JsonObject() });
            many["parameterSources"]!["p" + (3000 + i)] = new JsonObject { ["kind"] = "p", ["source"] = "parameters", ["offlineWriteCandidate"] = true, ["reason"] = null };
            manyRows.Append(3000 + i).Append(";t;1\n");
        }
        string manyRef = uploads.Upload(Encoding.UTF8.GetBytes(manyRows.ToString()), "many.csv");
        var manyBridge = new FakeBridge(many);
        Reject(() => Batch([To(null, "/projects/P/devices/D3/items/D3")], manyBridge, manyRef), "More than 200 ready rows of one drive object refuse the batch hand-off", "InvalidRequest", "page by page");
        Check(Batch([To(null, "/projects/P/devices/D3/items/D3")], manyBridge, manyRef, handoffOn: false)["targets"]![0]!["target"]!["statusCounts"]!["ready"]!.GetValue<int>() == 201,
            "Without handoff the same batch previews all of its rows");
        JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
        var parsedTargets = DriveParameterImportBatch.ParseTargets(Json("[{\"sourceDriveName\":\"A\",\"hardwarePath\":\"/p\",\"driveObjectIndex\":0},{\"referenceDriveName\":\"R\",\"hardwarePath\":\"/q\",\"driveObjectNumber\":2,\"projectName\":\"P\"}]"));
        Check(parsedTargets.Count == 2 && parsedTargets[0] == new DriveImportTarget("A", null, "/p", null, 0, null) && parsedTargets[1] == new DriveImportTarget(null, "R", "/q", 2, null, "P"), "targets parse into drive object selections");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("{}")), "targets must be an array", "InvalidRequest", "array");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[]")), "targets must not be empty", "InvalidRequest", "1..32");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[" + string.Join(",", Enumerable.Repeat("{\"hardwarePath\":\"/p\",\"driveObjectIndex\":0}", 33)) + "]")), "More than 32 targets are refused", "InvalidRequest", "1..32");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[{\"hardwarePath\":\"/p\",\"driveObjectIndex\":0,\"value\":1}]")), "Unknown target keys are refused", "InvalidRequest", "'value'");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[{\"driveObjectIndex\":0}]")), "A target needs hardwarePath", "InvalidRequest", "hardwarePath");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[{\"hardwarePath\":\"/p\",\"driveObjectIndex\":0.5}]")), "A handle must be an integer", "InvalidRequest", "integer");
        Reject(() => DriveParameterImportBatch.ParseTargets(Json("[{\"hardwarePath\":\" \",\"driveObjectIndex\":0}]")), "A blank hardwarePath is refused", "InvalidRequest", "nonblank");

        System.IO.File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { completed = true, nativeExecuted = false, count = checks.Count, checks }, BridgeProtocol.Json));
        foreach (var line in checks.Where(c => c.StartsWith("Genuine export", StringComparison.Ordinal))) Console.WriteLine("  " + line);
        Console.WriteLine($"PASS drive parameter import: {checks.Count} checks; synthetic golden files and scrubbed V21 export copies only.");
    }

    private static JsonObject Source(string name, byte[] bytes) => new()
    {
        ["artifactRef"] = "upload:golden",
        ["fileName"] = name,
        ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
        ["bytes"] = bytes.Length
    };

    private static ImportedRow Row(string name, string value, string kind) =>
        new(DriveImportText.Name(name, false)!, value, kind, value, null, 1, "Value (D)", null, "D");

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !System.IO.File.Exists(Path.Combine(directory.FullName, "TiaMcp.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("TiaMcp.slnx not found above the test output.");
    }

    // A drive object as Target() pre-joins it: drive_observe rows (value, unit, metadata limits) and parameterSources.
    private static JsonObject Target()
    {
        JsonObject Parameter(string name, int number, string? type, string text, string? max = null, string kind = "scalar") => new()
        {
            ["name"] = name,
            ["number"] = number,
            ["arrayIndex"] = name.Contains('[') ? int.Parse(name[(name.IndexOf('[') + 1)..name.IndexOf(']')]) : -1,
            ["parentName"] = null,
            ["unit"] = "s",
            ["access"] = "unknown",
            ["value"] = kind == "scalar" ? new JsonObject { ["kind"] = "scalar", ["type"] = type, ["text"] = text } : new JsonObject { ["kind"] = "reference", ["driveId"] = "DO@0", ["parameterName"] = "r2090.0", ["reason"] = null },
            ["metadata"] = new JsonObject { ["parameterText"] = "t", ["arrayLength"] = null, ["minValue"] = "0", ["maxValue"] = max, ["enumValues"] = null }
        };
        var parameters = new JsonArray(Parameter("p1120[0]", 1120, "System.Single", "10"), Parameter("p1121[0]", 1121, "System.Single", "10"), Parameter("p2000", 2000, "System.Single", "1500"),
            Parameter("p1300[0]", 1300, "System.UInt32", "0"), Parameter("p1300[1]", 1300, "System.UInt32", "0"), Parameter("p1082[0]", 1082, "System.Single", "1500", "21000"),
            Parameter("p971", 971, "System.UInt16", "0"), Parameter("p2079", 2079, "System.UInt32", "0"), Parameter("p1001[0]", 1001, "System.Single", "0"),
            Parameter("p840[0]", 840, null, "", kind: "reference"), Parameter("p1003[0]", 1003, "System.UInt32", "0"), Parameter("p1010[0]", 1010, "System.Boolean", "False"));
        var sources = new JsonObject();
        foreach (var row in parameters.OfType<JsonObject>())
        {
            string name = (string)row["name"]!; bool reference = (string?)row["value"]!["kind"] == "reference", protectedNumber = name == "p971";
            sources[name] = new JsonObject
            {
                ["kind"] = "p",
                ["source"] = "parameters",
                ["offlineWriteCandidate"] = !reference && !protectedNumber,
                ["reason"] = reference ? "Only scalar values are written; BICO references and unavailable values are not." : protectedNumber ? "Safety Integrated, commissioning, reset, save, identification and telegram selection parameters need dedicated workflows." : null
            };
        }
        return new JsonObject
        {
            ["hardwarePath"] = "/projects/P/devices/D/items/D",
            ["driveObjectIndex"] = 0,
            ["identity"] = new JsonObject { ["driveId"] = "DO@0", ["orderNumber"] = "6SL3210-1KE21-3AF1", ["firmware"] = "4.7.13" },
            ["parameters"] = parameters,
            ["parameterSources"] = sources,
            ["parameterNumbersMissing"] = new JsonArray(),
            ["observeWarnings"] = new JsonArray()
        };
    }

    /// <summary>drive_observe answers for one drive with one index-addressed drive object, split into pages of five parameters.</summary>
    private sealed class FakeBridge(params JsonObject[] targets) : IBridgeClient
    {
        public List<JsonObject> Calls { get; } = [];

        public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            if (operation != "drive_observe") throw new InvalidOperationException("Only drive_observe is read: " + operation);
            var args = JsonNode.Parse(JsonSerializer.Serialize(arguments, BridgeProtocol.Json))!.AsObject(); Calls.Add(args);
            int offset = (int)args["parameterOffset"]!;
            var target = targets.FirstOrDefault(t => (string?)t["hardwarePath"] == (string?)args["hardwarePath"]) ?? targets[0];
            var all = target["parameters"]!.AsArray().OfType<JsonObject>().ToArray();
            var page = all.Skip(offset).Take(5).ToArray();
            var sources = new JsonObject();
            foreach (var row in page) sources[(string)row["name"]!] = target["parameterSources"]![(string)row["name"]!]!.DeepClone();
            var response = new JsonObject
            {
                ["drives"] = new JsonArray(new JsonObject
                {
                    ["hardwarePath"] = target["hardwarePath"]!.DeepClone(),
                    ["driveObjects"] = new JsonArray(new JsonObject
                    {
                        ["driveObjectNumber"] = null,
                        ["driveObjectIndex"] = 0,
                        ["snapshot"] = new JsonObject { ["identity"] = target["identity"]!.DeepClone(), ["parameters"] = new JsonArray(page.Select(p => (JsonNode)p.DeepClone()).ToArray()) },
                        ["parameterSources"] = sources,
                        ["parameterNumbersMissing"] = new JsonArray(),
                        ["nextParameterOffset"] = offset + 5 < all.Length ? offset + 5 : null
                    })
                }),
                ["warnings"] = new JsonArray(new JsonObject { ["path"] = "/projects/P/devices/D/items/D#DO@0/driveObjectNumber", ["message"] = "unreadable" })
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(response, BridgeProtocol.Json));
        }
    }
}
