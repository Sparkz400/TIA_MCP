#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>F-I/O tag consistency of a safety program (docs/guides/engineering-workflows.md#reviewing-the-safety-program): for every
    /// absolute I/O operand the user F-blocks use, the configured hardware address range that holds it. An operand belongs in the user
    /// data of an F-module or of a drive's PROFIsafe telegram; one in a standard module, in the PROFIsafe frame, outside every module or
    /// across two items is reported. Pure: the worker reads the operands from the F-block exports and tag tables, and the ranges from
    /// the hardware (OpennessSession.SafetyReview.cs). A reading aid for the person who reviews and accepts the safety program in TIA,
    /// not a validation. Tested offline in tests/TiaMcp.HardwareEngineering.Tests/SafetyIoChecks.cs.</summary>
    internal static class SafetyIoRules
    {
        internal const string KindFModule = "fModule";
        internal const string KindFDriveTelegram = "fDriveTelegram";
        internal const string KindStandard = "standard";

        internal const string VerdictFUserData = "fUserData";
        internal const string VerdictFFrame = "fProfisafeFrame";
        internal const string VerdictFUndetermined = "fModuleSplitUndetermined";
        internal const string VerdictStandard = "standardModule";
        internal const string VerdictUnassigned = "unassigned";
        internal const string VerdictStraddles = "straddles";

        internal const string SeverityOk = "ok";
        internal const string SeverityWarning = "warning";
        internal const string SeverityCritical = "critical";

        /// <summary>One configured address range of a hardware item the PLC owns or may own.</summary>
        internal sealed class Range
        {
            /// <summary>The device item that carries the address; ModulePath is the F-module (Failsafe_FDestinationAddress) or drive it belongs to.</summary>
            internal string Path, Name, ModulePath, ModuleName;
            /// <summary>KindFModule, KindFDriveTelegram or KindStandard.</summary>
            internal string Kind;
            /// <summary>Input or Output (native AddressIoType); other address types never hold I/O operands.</summary>
            internal string IoType;
            internal int StartByte, LengthBits;
            /// <summary>Bytes of user data at the start of an F range, or null when the split is not established (SplitBasis says why).</summary>
            internal int? UserDataBytes;
            internal string SplitBasis;
            internal string FIoDbName;
            internal int? FIoDbNumber, TelegramNumber;
            internal string DriveObject;
            /// <summary>False when no controller of the range resolves to a PLC: the range may belong to the selected PLC.</summary>
            internal bool OwnerResolved = true;
        }

        /// <summary>One use of an operand in a user F-block.</summary>
        internal sealed class Operand
        {
            internal string Block, TagName, LogicalAddress;
            /// <summary>The member path of a structured tag ("Tag".member), classified at the tag's start address; null for a whole tag.</summary>
            internal string Member;
            /// <summary>read, write or unknown.</summary>
            internal string Access;
            internal int? Network;
        }

        /// <summary>Bytes of the PROFIsafe trailer behind the user data: the status or control byte and CRC2 of Failsafe_F_CRC_Length.</summary>
        internal static int? FrameBytes(string crcLength)
        {
            switch (crcLength)
            {
                case "TwoByteCRC": return 3;
                case "ThreeByteCRC": return 4;
                case "FourByteCRC": return 5;
                default: return null;
            }
        }

        /// <summary>User data bytes of an F-module range: the range minus the PROFIsafe trailer (status/control byte and CRC2), which
        /// PROFIsafe places behind the user data. Null with the reason when the CRC length is unreadable or the range is no whole bytes.</summary>
        internal static (int? Bytes, string Basis) FModuleUserData(int lengthBits, string crcLength)
        {
            if (lengthBits <= 0 || lengthBits % 8 != 0) return (null, "The range length " + lengthBits + " bits is not a whole number of bytes; the user data cannot be separated from the PROFIsafe frame.");
            var frame = FrameBytes(crcLength);
            if (frame == null) return (null, "Failsafe_F_CRC_Length is unreadable (" + (crcLength ?? "no value") + "); the user data cannot be separated from the PROFIsafe frame.");
            int bytes = lengthBits / 8 - frame.Value;
            if (bytes < 0) return (null, "The range of " + lengthBits / 8 + " bytes is shorter than the " + frame.Value + "-byte PROFIsafe trailer.");
            return (bytes, "PROFIsafe layout: user data first, then the status/control byte and the " + crcLength + " (" + frame.Value + " bytes) at the end of the range. Derived, not read from TIA.");
        }

        /// <summary>User data of a drive's PROFIsafe telegram range: telegram 30 carries the S_STW1/S_ZSW1 word (2 bytes), the layout safety_drive_tags uses.</summary>
        internal static (int? Bytes, string Basis) DriveTelegramUserData(int? telegram, int lengthBits)
        {
            if (telegram == 30 && lengthBits >= 16) return (2, "PROFIsafe telegram 30: the S_STW1/S_ZSW1 word in the first two bytes (the layout safety_drive_tags uses); the rest is the PROFIsafe frame.");
            return (null, "PROFIsafe telegram " + (telegram?.ToString(CultureInfo.InvariantCulture) ?? "unknown") + ": the user data length is not established here.");
        }

        /// <summary>The ranges with drives' PROFIsafe telegrams added. A device item range that lies wholly inside a telegram range of the
        /// same direction is the telegram's own submodule seen through the hardware walk; the telegram row replaces it.</summary>
        internal static List<Range> WithDriveTelegrams(IEnumerable<Range> ranges, IEnumerable<Range> telegrams)
        {
            var added = (telegrams ?? Enumerable.Empty<Range>()).ToList();
            var kept = ranges.Where(range => range.Kind == KindFDriveTelegram || !added.Any(telegram => telegram.IoType == range.IoType &&
                range.StartByte * 8 >= telegram.StartByte * 8 && range.StartByte * 8 + range.LengthBits <= telegram.StartByte * 8 + telegram.LengthBits)).ToList();
            kept.AddRange(added);
            return kept;
        }

        private sealed class Hit
        {
            internal Range Range;
            internal string Segment; // user, frame, undetermined, standard
            internal int FromBit, ToBit; // overlap with the operand, exclusive end
        }

        /// <summary>The verdict for one absolute I/O address against the ranges, or null when the address is no I/O address.</summary>
        internal static JObject Classify(string logicalAddress, IEnumerable<Range> ranges)
        {
            var io = TagAddressRules.Io(logicalAddress);
            if (io == null) return null;
            var (ioType, start, length) = io.Value;
            int end = start + length;
            var hits = new List<Hit>();
            foreach (var range in ranges.Where(r => string.Equals(r.IoType, ioType, StringComparison.Ordinal) && r.LengthBits > 0))
            {
                int rangeStart = range.StartByte * 8, rangeEnd = rangeStart + range.LengthBits;
                if (start >= rangeEnd || rangeStart >= end) continue;
                if (range.Kind == KindStandard) { hits.Add(new Hit { Range = range, Segment = "standard", FromBit = Math.Max(start, rangeStart), ToBit = Math.Min(end, rangeEnd) }); continue; }
                if (range.UserDataBytes == null) { hits.Add(new Hit { Range = range, Segment = "undetermined", FromBit = Math.Max(start, rangeStart), ToBit = Math.Min(end, rangeEnd) }); continue; }
                int split = Math.Min(rangeEnd, rangeStart + range.UserDataBytes.Value * 8);
                int userFrom = Math.Max(start, rangeStart), userTo = Math.Min(end, split), frameFrom = Math.Max(start, split), frameTo = Math.Min(end, rangeEnd);
                if (userFrom < userTo) hits.Add(new Hit { Range = range, Segment = "user", FromBit = userFrom, ToBit = userTo });
                if (frameFrom < frameTo) hits.Add(new Hit { Range = range, Segment = "frame", FromBit = frameFrom, ToBit = frameTo });
            }
            int covered = CoveredBits(hits, start, end);
            var items = hits.Select(hit => hit.Range.ModulePath ?? hit.Range.Path).Distinct(StringComparer.Ordinal).ToArray();
            var segments = hits.Select(hit => hit.Segment).Distinct(StringComparer.Ordinal).ToArray();
            string verdict;
            if (hits.Count == 0) verdict = VerdictUnassigned;
            else if (items.Length > 1 || covered < length || segments.Length > 1) verdict = VerdictStraddles;
            else if (segments[0] == "standard") verdict = VerdictStandard;
            else if (segments[0] == "undetermined") verdict = VerdictFUndetermined;
            else if (segments[0] == "frame") verdict = VerdictFFrame;
            else verdict = VerdictFUserData;
            string severity = verdict == VerdictFUserData ? SeverityOk : verdict == VerdictFUndetermined ? SeverityWarning : SeverityCritical;
            bool ownerUnresolved = hits.Any(hit => !hit.Range.OwnerResolved);
            if (verdict == VerdictFUserData && ownerUnresolved) severity = SeverityWarning;
            return new JObject
            {
                ["logicalAddress"] = logicalAddress, ["ioType"] = ioType, ["startBit"] = start, ["lengthBits"] = length,
                ["verdict"] = verdict, ["severity"] = severity,
                ["hardware"] = new JArray(hits.Select(hit => new JObject
                {
                    ["path"] = hit.Range.Path, ["name"] = hit.Range.Name, ["modulePath"] = hit.Range.ModulePath, ["moduleName"] = hit.Range.ModuleName, ["kind"] = hit.Range.Kind,
                    ["ioType"] = hit.Range.IoType, ["startByte"] = hit.Range.StartByte, ["lengthBits"] = hit.Range.LengthBits, ["range"] = RangeText(hit.Range),
                    ["userDataBytes"] = hit.Range.UserDataBytes, ["segment"] = hit.Segment, ["splitBasis"] = hit.Range.Kind == KindStandard ? null : hit.Range.SplitBasis,
                    ["fIoDbName"] = hit.Range.FIoDbName, ["fIoDbNumber"] = hit.Range.FIoDbNumber, ["telegramNumber"] = hit.Range.TelegramNumber,
                    ["driveObject"] = hit.Range.DriveObject, ["ownerResolved"] = hit.Range.OwnerResolved,
                })),
                ["ownerResolved"] = !ownerUnresolved,
                ["message"] = Message(verdict, logicalAddress, hits),
            };
        }

        private static int CoveredBits(List<Hit> hits, int start, int end)
        {
            int covered = 0;
            for (int bit = start; bit < end; bit++) if (hits.Any(hit => bit >= hit.FromBit && bit < hit.ToBit)) covered++;
            return covered;
        }

        /// <summary>The configured range in TIA notation, for example I 2000..2001 or Q 4.0..4.7.</summary>
        internal static string RangeText(Range range)
        {
            string area = range.IoType == "Input" ? "I" : range.IoType == "Output" ? "Q" : range.IoType;
            if (range.LengthBits % 8 == 0) return area + " " + range.StartByte + ".." + (range.StartByte + range.LengthBits / 8 - 1);
            int last = range.StartByte * 8 + range.LengthBits - 1;
            return area + " " + range.StartByte + ".0.." + last / 8 + "." + last % 8;
        }

        private static string Describe(Range range) => (range.Kind == KindFDriveTelegram ? "the PROFIsafe telegram " + range.TelegramNumber + " of drive " + (range.ModuleName ?? range.ModulePath)
            : range.Kind == KindFModule ? "the F-module " + (range.ModuleName ?? range.ModulePath) : "the standard module " + (range.Name ?? range.Path)) + " (" + RangeText(range) + ")";

        private static string Message(string verdict, string address, List<Hit> hits)
        {
            var first = hits.FirstOrDefault()?.Range;
            switch (verdict)
            {
                case VerdictFUserData: return address + " lies in the user data of " + Describe(first) + ".";
                case VerdictFUndetermined: return address + " lies in " + Describe(first) + ", whose user data cannot be separated from its PROFIsafe frame here: " + first.SplitBasis;
                case VerdictFFrame: return address + " lies in the PROFIsafe frame of " + Describe(first) + ", not in its user data.";
                case VerdictStandard: return address + " lies in " + Describe(first) + ", not in an F-module: the safety program reads or writes standard I/O there.";
                case VerdictUnassigned: return address + " lies in no configured address range of the PLC's hardware.";
                default: return address + " spans " + string.Join(" and ", hits.Select(hit => hit.Segment + " of " + Describe(hit.Range)).Distinct(StringComparer.Ordinal)) + " or unconfigured bits.";
            }
        }

        /// <summary>The F-I/O check of a safety program. operands: every use of an absolute I/O operand (directly or through a tag) in
        /// the user F-blocks that could be read; unreadBlocks: user F-blocks that could not be read (know-how protected, inconsistent or
        /// not exportable). Rows are one per address and tag; unused F-I/O is reported only when no user F-block is unread.</summary>
        internal static JObject Check(IEnumerable<Operand> operands, IReadOnlyCollection<Range> ranges, IReadOnlyCollection<string> unreadBlocks, IReadOnlyCollection<string> unresolvedOperands = null)
        {
            var rows = new List<JObject>();
            foreach (var group in operands.Where(op => TagAddressRules.Io(op.LogicalAddress) != null)
                .GroupBy(op => (op.TagName ?? "") + "\n" + op.LogicalAddress.Trim().ToUpperInvariant(), StringComparer.Ordinal))
            {
                var first = group.First();
                var row = Classify(first.LogicalAddress.Trim(), ranges);
                row["tagName"] = first.TagName;
                var accesses = group.Select(op => op.Access ?? "unknown").Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToArray();
                row["access"] = accesses.Length == 1 ? accesses[0] : accesses.Contains("unknown") ? "unknown" : "readWrite";
                row["blocks"] = new JArray(group.Select(op => op.Block).Where(b => b != null).Distinct(StringComparer.Ordinal).OrderBy(b => b, StringComparer.Ordinal));
                row["uses"] = new JArray(group.Select(op => new JObject { ["block"] = op.Block, ["network"] = op.Network, ["access"] = op.Access ?? "unknown", ["member"] = op.Member }));
                var members = group.Select(op => op.Member).Where(m => m != null).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToArray();
                if (members.Length > 0)
                {
                    row["members"] = new JArray(members);
                    row["memberOffsetUnresolved"] = true;
                    if (row.Value<string>("severity") == SeverityOk) row["severity"] = SeverityWarning;
                    row["message"] = row.Value<string>("message") + " Members " + string.Join(", ", members) + " are classified at the tag's start address; their own offsets are not resolved.";
                }
                if (first.TagName != null) row["message"] = "Tag " + first.TagName + ": " + row.Value<string>("message");
                rows.Add(row);
            }
            int Rank(string severity) => severity == SeverityCritical ? 0 : severity == SeverityWarning ? 1 : 2;
            rows = rows.OrderBy(row => Rank(row.Value<string>("severity"))).ThenBy(row => row.Value<string>("ioType"), StringComparer.Ordinal)
                .ThenBy(row => row.Value<int>("startBit")).ThenBy(row => row.Value<string>("tagName"), StringComparer.Ordinal).ToList();
            var counts = new JObject();
            foreach (var verdict in new[] { VerdictFUserData, VerdictFUndetermined, VerdictFFrame, VerdictStandard, VerdictUnassigned, VerdictStraddles })
                counts[verdict] = rows.Count(row => row.Value<string>("verdict") == verdict);
            var unread = (unreadBlocks ?? Array.Empty<string>()).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var unresolved = (unresolvedOperands ?? Array.Empty<string>()).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            bool complete = unread.Length == 0 && unresolved.Length == 0;
            return new JObject
            {
                ["operands"] = new JArray(rows), ["counts"] = counts,
                ["critical"] = rows.Count(row => row.Value<string>("severity") == SeverityCritical),
                ["warnings"] = rows.Count(row => row.Value<string>("severity") == SeverityWarning),
                ["unreadBlocks"] = new JArray(unread), ["unresolvedOperands"] = new JArray(unresolved),
                ["unusedFIo"] = complete ? UnusedFIo(rows, ranges) : null,
                ["unusedFIoUndetermined"] = complete ? null : unread.Length > 0 ? "User F-blocks could not be read (" + string.Join(", ", unread) + "), so no F-I/O is reported as unused."
                    : "Global operands resolve to no PLC tag or block (" + string.Join(", ", unresolved.Take(10)) + "), so no F-I/O is reported as unused.",
                ["scope"] = "Absolute I/O operands of the user F-blocks (F-LAD/F-FBD), directly or through a PLC tag, matched with the configured address ranges of the hardware the PLC owns or may own. " +
                    "F-module user data is derived from the range length and Failsafe_F_CRC_Length (PROFIsafe places the status/control byte and CRC behind the user data); a drive's PROFIsafe telegram 30 holds its user data in the first word. " +
                    "F-I/O DB members (QBAD, PASS_OUT, ACK_REI and the like) are not I/O operands. A reading aid, not a validation of the safety program.",
            };
        }

        /// <summary>F-modules and drive telegrams with user data that no row touches; a module whose split is undetermined counts as used when any row touches it.</summary>
        private static JArray UnusedFIo(List<JObject> rows, IReadOnlyCollection<Range> ranges)
        {
            var used = new HashSet<string>(rows.SelectMany(row => (row["hardware"] as JArray ?? new JArray()).OfType<JObject>())
                .Where(hit => hit.Value<string>("kind") != KindStandard && hit.Value<string>("segment") != "frame")
                .Select(hit => hit.Value<string>("modulePath") ?? hit.Value<string>("path")), StringComparer.Ordinal);
            var result = new JArray();
            foreach (var module in ranges.Where(r => r.Kind != KindStandard).GroupBy(r => r.ModulePath ?? r.Path, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                if (used.Contains(module.Key)) continue;
                // Only ranges that hold user data, or whose split is unknown, make an F-module something the safety program can use.
                var data = module.Where(r => r.UserDataBytes == null || r.UserDataBytes > 0).ToArray();
                if (data.Length == 0) continue;
                var first = module.First();
                result.Add(new JObject
                {
                    ["modulePath"] = module.Key, ["moduleName"] = first.ModuleName, ["kind"] = first.Kind, ["fIoDbName"] = first.FIoDbName, ["telegramNumber"] = first.TelegramNumber,
                    ["userData"] = new JArray(data.Select(r => new JObject { ["ioType"] = r.IoType, ["range"] = RangeText(r), ["userDataBytes"] = r.UserDataBytes })),
                    ["note"] = "No user F-block reads or writes this " + (first.Kind == KindFDriveTelegram ? "PROFIsafe telegram's" : "F-module's") + " user data through an I/O operand.",
                });
            }
            return result;
        }

        /// <summary>Why a safety-program tag cannot move to target, or null. The target must lie wholly in the user data of one F-module
        /// or drive telegram the selected PLC owns, in the same direction as the current address.</summary>
        internal static string AddressTargetRefusal(string currentAddress, string targetAddress, IReadOnlyCollection<Range> ranges, out JObject verdict)
        {
            verdict = null;
            var target = TagAddressRules.Io(targetAddress);
            if (target == null) return "The new LogicalAddress " + targetAddress + " is no absolute input or output address; a safety-program tag stays on F-I/O.";
            var current = TagAddressRules.Io(currentAddress);
            if (current != null && current.Value.IoType != target.Value.IoType)
                return "The new LogicalAddress " + targetAddress + " is an " + target.Value.IoType.ToLowerInvariant() + " and the tag is an " + current.Value.IoType.ToLowerInvariant() + "; the direction stays.";
            verdict = Classify(targetAddress, ranges);
            if (verdict.Value<string>("verdict") != VerdictFUserData)
                return "The new LogicalAddress must lie in the user data of an F-module or PROFIsafe telegram the selected F-PLC owns: " + verdict.Value<string>("message");
            if (verdict.Value<bool?>("ownerResolved") != true)
                return "The F-I/O at " + targetAddress + " has no controller that resolves to the selected F-PLC.";
            return null;
        }

        /// <summary>The rows of a check whose address lies in one hardware range: what an address change of that range leaves behind.</summary>
        internal static JArray OperandsIn(JObject check, string ioType, int startByte, int lengthBits)
        {
            var result = new JArray();
            foreach (var row in (check?["operands"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if (row.Value<string>("ioType") != ioType) continue;
                int start = row.Value<int>("startBit"), end = start + row.Value<int>("lengthBits");
                if (start < startByte * 8 + lengthBits && startByte * 8 < end)
                    result.Add(new JObject { ["tagName"] = row["tagName"], ["logicalAddress"] = row["logicalAddress"], ["access"] = row["access"], ["blocks"] = row["blocks"]?.DeepClone() });
            }
            return result;
        }
    }
}
