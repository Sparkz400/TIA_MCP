using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

// F-I/O tag consistency of a safety program (SafetyIoRules): which configured hardware range holds each I/O operand of the user
// F-blocks. Synthetic hardware: a standard IO device whose 16-bit control word sits at Q2000..2001, an F-DQ moved to Q2049, an F-DI
// at I10, a second F-DI nobody uses, an F-module with an unreadable CRC length and a drive's PROFIsafe telegram 30. No native evidence.
internal static class SafetyIoChecks
{
    private const string Display = "/projects/P/devices/Display/items/Rack/items/Head/items/Control";
    private const string Fdq = "/projects/P/devices/Et200/items/Rack/items/FDQ";
    private const string Fdi = "/projects/P/devices/Et200/items/Rack/items/FDI";
    private const string Fdi2 = "/projects/P/devices/Et200/items/Rack/items/FDI2";
    private const string Unknown = "/projects/P/devices/Et200/items/Rack/items/FAI";
    private const string Drive = "/projects/P/devices/Drive/items/Drive";

    private static SafetyIoRules.Range F(string path, string ioType, int start, int bytes, string crc, string db)
    {
        var (user, basis) = SafetyIoRules.FModuleUserData(bytes * 8, crc);
        return new SafetyIoRules.Range { Path = path, Name = path.Split('/').Last(), ModulePath = path, ModuleName = path.Split('/').Last(), Kind = SafetyIoRules.KindFModule,
            IoType = ioType, StartByte = start, LengthBits = bytes * 8, UserDataBytes = user, SplitBasis = basis, FIoDbName = db };
    }

    internal static List<SafetyIoRules.Range> Hardware() => new List<SafetyIoRules.Range>
    {
        new SafetyIoRules.Range { Path = Display, Name = "Control", Kind = SafetyIoRules.KindStandard, IoType = "Output", StartByte = 2000, LengthBits = 16 },
        new SafetyIoRules.Range { Path = Display, Name = "Control", Kind = SafetyIoRules.KindStandard, IoType = "Input", StartByte = 2000, LengthBits = 32 },
        // F-DQ: one byte of outputs plus a 3-byte-CRC PROFIsafe trailer; its input range is the status byte and CRC only.
        F(Fdq, "Output", 2049, 5, "ThreeByteCRC", "F02049_FDQ"),
        F(Fdq, "Input", 2049, 4, "ThreeByteCRC", "F02049_FDQ"),
        // F-DI: channel byte and value-status byte, then the trailer.
        F(Fdi, "Input", 10, 6, "ThreeByteCRC", "F00010_FDI"),
        F(Fdi, "Output", 10, 4, "ThreeByteCRC", "F00010_FDI"),
        F(Fdi2, "Input", 20, 6, "ThreeByteCRC", "F00020_FDI"),
        F(Unknown, "Input", 30, 8, null, "F00030_FAI"),
        new SafetyIoRules.Range { Path = Drive + "/telegrams/30", Name = "Telegram 30", ModulePath = Drive, ModuleName = "Drive", Kind = SafetyIoRules.KindFDriveTelegram, IoType = "Input",
            StartByte = 100, LengthBits = 48, TelegramNumber = 30, DriveObject = "Drive_1", UserDataBytes = SafetyIoRules.DriveTelegramUserData(30, 48).Bytes, SplitBasis = SafetyIoRules.DriveTelegramUserData(30, 48).Basis },
        new SafetyIoRules.Range { Path = Drive + "/telegrams/30", Name = "Telegram 30", ModulePath = Drive, ModuleName = "Drive", Kind = SafetyIoRules.KindFDriveTelegram, IoType = "Output",
            StartByte = 100, LengthBits = 48, TelegramNumber = 30, DriveObject = "Drive_1", UserDataBytes = 2, SplitBasis = "telegram 30" },
    };

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS " + label); }
        var hardware = Hardware();
        string Verdict(string address) => SafetyIoRules.Classify(address, hardware)?.Value<string>("verdict");

        // The PROFIsafe trailer and the user data split.
        Check(SafetyIoRules.FModuleUserData(40, "ThreeByteCRC").Bytes == 1, "a 5-byte F range with a 3-byte CRC holds one byte of user data");
        Check(SafetyIoRules.FModuleUserData(48, "FourByteCRC").Bytes == 1, "a 6-byte F range with a 4-byte CRC holds one byte of user data");
        Check(SafetyIoRules.FModuleUserData(32, "ThreeByteCRC").Bytes == 0, "a 4-byte F range with a 3-byte CRC is all frame");
        Check(SafetyIoRules.FModuleUserData(16, "ThreeByteCRC").Bytes == null, "a range shorter than the trailer has no established split");
        Check(SafetyIoRules.FModuleUserData(40, null).Bytes == null && SafetyIoRules.FModuleUserData(40, null).Basis.Contains("Failsafe_F_CRC_Length"), "an unreadable CRC length leaves the split undetermined and says why");
        Check(SafetyIoRules.FModuleUserData(12, "ThreeByteCRC").Bytes == null, "a range of no whole bytes has no established split");
        Check(SafetyIoRules.DriveTelegramUserData(30, 48).Bytes == 2 && SafetyIoRules.DriveTelegramUserData(31, 48).Bytes == null, "only telegram 30 has an established user data word");

        // The field finding: a safety output on a standard device's control word, the F-DQ moved elsewhere.
        var field = SafetyIoRules.Classify("%Q2000.5", hardware);
        Check(field.Value<string>("verdict") == SafetyIoRules.VerdictStandard && field.Value<string>("severity") == SafetyIoRules.SeverityCritical, "a safety output in a standard module's control word is critical");
        Check(field.Value<string>("message").Contains("standard module Control") && field["hardware"][0].Value<string>("range") == "Q 2000..2001", "the finding names the standard item and its range");
        Check(Verdict("%Q2049.0") == SafetyIoRules.VerdictFUserData && Verdict("%Q2049.7") == SafetyIoRules.VerdictFUserData, "the moved F-DQ's output byte is user data");
        Check(Verdict("%Q2050.0") == SafetyIoRules.VerdictFFrame && Verdict("%Q2053.7") == SafetyIoRules.VerdictFFrame, "the F-DQ's control byte and CRC are its PROFIsafe frame");
        Check(Verdict("%Q2054.0") == SafetyIoRules.VerdictUnassigned, "the byte after the F-DQ is unassigned");
        Check(Verdict("%I2049.0") == SafetyIoRules.VerdictFFrame, "the F-DQ's input range holds no user data: an input there reads the frame");

        // Input against output: the same byte number in the other direction is another range.
        Check(Verdict("%I10.3") == SafetyIoRules.VerdictFUserData && Verdict("%Q10.3") == SafetyIoRules.VerdictFFrame, "direction selects the range: F-DI input user data, its output range is frame");
        Check(Verdict("%E10.3") == SafetyIoRules.VerdictFUserData && Verdict("%A2000.5") == SafetyIoRules.VerdictStandard, "German mnemonics classify like international ones");

        // Multi-byte operands.
        Check(Verdict("%IW10") == SafetyIoRules.VerdictFUserData, "a word inside the F-DI's two user data bytes is user data");
        Check(Verdict("%IW11") == SafetyIoRules.VerdictStraddles, "a word across the last user data byte and the status byte straddles");
        Check(Verdict("%ID10") == SafetyIoRules.VerdictStraddles, "a double word across user data and frame straddles");
        Check(Verdict("%QW1999") == SafetyIoRules.VerdictStraddles, "a word half outside a standard module straddles");
        Check(Verdict("%IB12") == SafetyIoRules.VerdictFFrame, "a byte in the F-DI's frame is frame");
        Check(Verdict("%QB2001") == SafetyIoRules.VerdictStandard, "a byte in the standard control word is standard");
        var across = SafetyIoRules.Classify("%ID2000", new List<SafetyIoRules.Range>(hardware) {
            new SafetyIoRules.Range { Path = "/projects/P/devices/Other", Kind = SafetyIoRules.KindStandard, IoType = "Input", StartByte = 2004, LengthBits = 8 } });
        Check(across.Value<string>("verdict") == SafetyIoRules.VerdictStandard, "a double word wholly inside one standard input range is standard");
        var twoItems = SafetyIoRules.Classify("%ID2002", new List<SafetyIoRules.Range>(hardware) {
            new SafetyIoRules.Range { Path = "/projects/P/devices/Other", Kind = SafetyIoRules.KindStandard, IoType = "Input", StartByte = 2004, LengthBits = 8 } });
        Check(twoItems.Value<string>("verdict") == SafetyIoRules.VerdictStraddles && ((JArray)twoItems["hardware"]).Count == 2, "a double word across two items straddles and names both");

        // Unknown split, drive telegrams, unassigned and non-I/O operands.
        Check(Verdict("%I30.0") == SafetyIoRules.VerdictFUndetermined && SafetyIoRules.Classify("%I30.0", hardware).Value<string>("severity") == SafetyIoRules.SeverityWarning, "an F-module without a CRC length is undetermined, a warning");
        Check(Verdict("%I100.0") == SafetyIoRules.VerdictFUserData && Verdict("%I101.7") == SafetyIoRules.VerdictFUserData, "S_ZSW1 bits of telegram 30 are user data");
        Check(Verdict("%I102.0") == SafetyIoRules.VerdictFFrame, "the telegram's PROFIsafe frame is frame");
        Check(SafetyIoRules.Classify("%I100.0", hardware)["hardware"][0].Value<string>("driveObject") == "Drive_1", "a telegram verdict names the drive object");
        Check(Verdict("%I5000.0") == SafetyIoRules.VerdictUnassigned, "an input outside every range is unassigned");
        Check(Verdict("%M10.0") == null && Verdict("\"Data\".x") == null && Verdict("") == null, "bit memory and symbols are no I/O operands");

        // Ownership: an F range whose controller does not resolve stays a warning.
        var unresolved = new List<SafetyIoRules.Range> { F(Fdi, "Input", 10, 6, "ThreeByteCRC", "F00010_FDI") };
        unresolved[0].OwnerResolved = false;
        var weak = SafetyIoRules.Classify("%I10.0", unresolved);
        Check(weak.Value<string>("verdict") == SafetyIoRules.VerdictFUserData && weak.Value<string>("severity") == SafetyIoRules.SeverityWarning && weak.Value<bool>("ownerResolved") == false,
            "user data with unresolved ownership is a warning");

        // The whole check: one row per tag and address, ordered critical first, unused F-I/O only with every block read.
        var operands = new[]
        {
            new SafetyIoRules.Operand { Block = "F_Main", TagName = "Out_MainContactor", LogicalAddress = "%Q2000.5", Access = "write", Network = 4 },
            new SafetyIoRules.Operand { Block = "F_Door", TagName = "Out_MainContactor", LogicalAddress = "%Q2000.5", Access = "read", Network = 1 },
            new SafetyIoRules.Operand { Block = "F_Main", TagName = "In_EStop", LogicalAddress = "%I10.0", Access = "read", Network = 1 },
            new SafetyIoRules.Operand { Block = "F_Main", TagName = "Drive_Sto", LogicalAddress = "%Q100.0", Access = "write", Network = 2 },
            new SafetyIoRules.Operand { Block = "F_Main", TagName = "Flag", LogicalAddress = "%M0.0", Access = "write", Network = 2 },
            new SafetyIoRules.Operand { Block = "F_Main", TagName = null, LogicalAddress = "%I30.1", Access = "read", Network = 3 },
        };
        var check = SafetyIoRules.Check(operands, hardware, Array.Empty<string>());
        var rows = ((JArray)check["operands"]).Cast<JObject>().ToArray();
        Check(rows.Length == 4, "bit memory is left out and one tag on one address is one row");
        Check(rows[0].Value<string>("tagName") == "Out_MainContactor" && rows[0].Value<string>("access") == "readWrite" && rows[0]["blocks"].Count() == 2, "rows merge accesses and blocks, critical first");
        Check(rows[0].Value<string>("message").StartsWith("Tag Out_MainContactor: %Q2000.5", StringComparison.Ordinal), "the message names the tag");
        Check(check.Value<int>("critical") == 1 && check.Value<int>("warnings") == 1 && check["counts"].Value<int>("fUserData") == 2, "counts by severity and verdict");
        var unused = ((JArray)check["unusedFIo"]).Cast<JObject>().Select(row => row.Value<string>("modulePath")).ToArray();
        Check(unused.Contains(Fdi2) && unused.Contains(Fdq) && !unused.Contains(Fdi) && !unused.Contains(Unknown) && !unused.Contains(Drive), "unused F-I/O lists the F-modules whose user data nothing touches");
        var incomplete = SafetyIoRules.Check(operands, hardware, new[] { "F_Protected" });
        Check(incomplete["unusedFIo"].Type == JTokenType.Null && incomplete.Value<string>("unusedFIoUndetermined").Contains("F_Protected"), "an unread F-block leaves unused F-I/O undetermined");
        var frameOnly = SafetyIoRules.Check(new[] { new SafetyIoRules.Operand { Block = "F_Main", TagName = "Ctl", LogicalAddress = "%Q2050.0", Access = "write" } }, hardware, Array.Empty<string>());
        Check(((JArray)frameOnly["unusedFIo"]).Any(row => row.Value<string>("modulePath") == Fdq), "an operand in the frame does not make the F-module used");

        // Address changes of a safety-program tag (tag_set with safetyAcknowledged).
        Check(SafetyIoRules.AddressTargetRefusal("%Q2000.5", "%Q2049.5", hardware, out var ok) == null && ok.Value<string>("verdict") == SafetyIoRules.VerdictFUserData, "a move into the F-DQ's user data is admitted");
        Check(SafetyIoRules.AddressTargetRefusal("%Q2000.5", "%Q2000.6", hardware, out _).Contains("standard module"), "a move within the standard module is refused");
        Check(SafetyIoRules.AddressTargetRefusal("%Q2000.5", "%Q2050.0", hardware, out _).Contains("PROFIsafe frame"), "a move into the frame is refused");
        Check(SafetyIoRules.AddressTargetRefusal("%Q2000.5", "%I10.0", hardware, out _).Contains("direction"), "a move to the other direction is refused");
        Check(SafetyIoRules.AddressTargetRefusal("%Q2000.5", "%M0.0", hardware, out _) != null, "a move to bit memory is refused");
        Check(SafetyIoRules.AddressTargetRefusal("%I10.0", "%I10.0", unresolved, out _).Contains("resolves"), "a move onto F-I/O of unresolved ownership is refused");

        // What an F-module address change leaves behind.
        var left = SafetyIoRules.OperandsIn(check, "Output", 2000, 16);
        Check(left.Count == 1 && left[0].Value<string>("tagName") == "Out_MainContactor", "operands in a range are listed for an address change");
        Check(SafetyIoRules.OperandsIn(check, "Input", 2000, 16).Count == 0, "operands of the other direction are not");
        Check(SafetyIoRules.RangeText(new SafetyIoRules.Range { IoType = "Input", StartByte = 4, LengthBits = 3 }) == "I 4.0..4.2", "a bit range prints with bits");

        // A drive's PROFIsafe submodule seen by the hardware walk gives way to its telegram row.
        var walk = new List<SafetyIoRules.Range>
        {
            new SafetyIoRules.Range { Path = Drive + "/items/Safety", Kind = SafetyIoRules.KindStandard, IoType = "Input", StartByte = 100, LengthBits = 48 },
            new SafetyIoRules.Range { Path = Drive + "/items/Std1", Kind = SafetyIoRules.KindStandard, IoType = "Input", StartByte = 106, LengthBits = 32 },
        };
        var telegram = hardware.Where(range => range.Kind == SafetyIoRules.KindFDriveTelegram && range.IoType == "Input").ToList();
        var merged = SafetyIoRules.WithDriveTelegrams(walk, telegram);
        Check(merged.Count == 2 && merged.Any(range => range.Path.EndsWith("/items/Std1", StringComparison.Ordinal)) && merged.Any(range => range.Kind == SafetyIoRules.KindFDriveTelegram),
            "a drive's telegram replaces its own submodule range and keeps the standard telegram");
        Check(SafetyIoRules.Classify("%I100.0", merged).Value<string>("verdict") == SafetyIoRules.VerdictFUserData, "after the merge the S_ZSW1 bit is user data, not a straddle");
        return count;
    }
}
