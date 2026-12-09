#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    /// <summary>
    /// Pure rules of the IO address band verification (read-only drive_io_address_band_plan) and of the drive_address_band_move
    /// change kind (#370 part 3). A band is every configured Input and Output byte range of the project: DeviceItem.Addresses of
    /// every hardware item and Telegram.Addresses of every Startdrive drive object (Startdrive telegram ranges are not listed in
    /// DeviceItem.Addresses). Two ranges of one I/O type conflict when their bytes overlap and they share an owning PLC or either
    /// owner is unresolved, exactly as DeviceIdentityRules.Overlaps (drive_replace_from_reference) and drive_telegram_set decide.
    ///
    /// The plan lists the ranges, the occupied bands per I/O type, every overlap, and for the selected drives a free range of the
    /// requested size and alignment (the drives' own ranges do not count, they move) with one planned start per telegram address.
    /// The move kind writes explicit telegram start addresses: every move names its current start (expectedStartAddress), all
    /// planned ranges are checked against every other range before the first write and again at apply, the writes run in an
    /// order where no write lands on a range that has not moved away yet (a cycle refuses), and apply reads the whole band back.
    /// No device state is changed to reserve addresses (no IsIoDevice flip). No Siemens types: tests/TiaMcp.HardwareEngineering.Tests
    /// checks every decision offline.
    /// </summary>
    internal static class DriveAddressBandRules
    {
        internal const string Kind = "drive_address_band_move";
        internal const string PlanOperation = "drive_io_address_band_plan";
        internal const int MaxMoves = 256;
        internal const int MaxDrives = 256;
        /// <summary>The upper search bound by default: the last I/O byte of an S7-1500 CPU's address area (32 KiB).</summary>
        internal const int DefaultSearchEnd = 32767;
        internal const string TelegramSource = "Telegram.Addresses", ItemSource = "DeviceItem.Addresses";
        internal static readonly string[] IoTypes = { "Input", "Output" };

        private static readonly string[] MoveFields = { "moves", "acceptAddressChange", "acknowledgedTags" };
        private static readonly string[] MoveRowFields = { "hardwarePath", DriveObjectRules.Number, DriveObjectRules.Index, "telegram", "address", "expectedStartAddress", "startAddress" };
        private static readonly Regex AddressId = new Regex(@"^(Input|Output)(#[0-9]{1,2})?$", RegexOptions.CultureInvariant);
        private static readonly Regex TelegramId = new Regex(@"^[A-Za-z]{1,48}(#[0-9]{1,3})?$", RegexOptions.CultureInvariant);

        internal const string FingerprintScope = " drive_address_band_move additionally covers every configured Input and Output range of the project (DeviceItem.Addresses of every item and Telegram.Addresses of every Startdrive drive object) with its start, length and owning PLCs.";

        // ---------------------------------------------------------------- band

        /// <summary>
        /// The band rows: only Input and Output ranges with a start and a positive length; each gets lengthBytes, endAddress
        /// (inclusive), ownerResolved and a key. A range reported both by a telegram and by a device item of the same device
        /// (same I/O type, start and length) is listed once, as the telegram's. Ordered by I/O type, start and key.
        /// </summary>
        internal static JArray Normalize(IEnumerable<JObject> raw)
        {
            var rows = new List<JObject>();
            foreach (var source in raw ?? Enumerable.Empty<JObject>())
            {
                string io = source.Value<string>("ioType");
                if (Array.IndexOf(IoTypes, io) < 0 || !Usable(source, out int start, out int bytes)) continue;
                var row = (JObject)source.DeepClone();
                row["lengthBytes"] = bytes;
                row["endAddress"] = start + bytes - 1;
                var owners = (row["owners"] as JArray ?? new JArray()).Values<string>().Where(owner => owner != null).Distinct(StringComparer.Ordinal).OrderBy(owner => owner, StringComparer.Ordinal).ToArray();
                row["owners"] = new JArray(owners);
                row["ownerResolved"] = owners.Length != 0;
                row["key"] = Key(row);
                rows.Add(row);
            }
            var telegrams = rows.Where(row => row.Value<string>("source") == TelegramSource).ToList();
            rows.RemoveAll(row => row.Value<string>("source") != TelegramSource && telegrams.Any(t => t.Value<string>("devicePath") == row.Value<string>("devicePath")
                && t.Value<string>("ioType") == row.Value<string>("ioType") && t.Value<int>("startAddress") == row.Value<int>("startAddress") && t.Value<int>("lengthBits") == row.Value<int>("lengthBits")));
            return new JArray(rows.OrderBy(row => row.Value<string>("ioType"), StringComparer.Ordinal).ThenBy(row => row.Value<int>("startAddress")).ThenBy(row => row.Value<string>("key"), StringComparer.Ordinal));
        }

        /// <summary>The stable identity of a band row: a telegram address by hardware path, drive object handle, telegram and address
        /// id (as drive_observe reports them); a device-item range by item path and range id.</summary>
        internal static string Key(JObject row) => row.Value<string>("source") == TelegramSource
            ? TelegramKey(row.Value<string>("hardwarePath"), Handle(row), row.Value<string>("telegram"), row.Value<string>("address"))
            : row.Value<string>("path") + "#" + row.Value<string>("range");

        internal static string TelegramKey(string hardwarePath, string handle, string telegram, string address) => hardwarePath + "#" + handle + ":" + telegram + "/" + address;

        private static string Handle(JObject row) => row[DriveObjectRules.Number] != null && row[DriveObjectRules.Number].Type == JTokenType.Integer
            ? "DO" + row.Value<long>(DriveObjectRules.Number).ToString(CultureInfo.InvariantCulture)
            : "DO@" + (row[DriveObjectRules.Index]?.Type == JTokenType.Integer ? row.Value<long>(DriveObjectRules.Index).ToString(CultureInfo.InvariantCulture) : "?");

        private static bool Usable(JObject row, out int start, out int bytes)
        {
            start = 0; bytes = 0;
            if (row["startAddress"]?.Type != JTokenType.Integer || row["lengthBits"]?.Type != JTokenType.Integer) return false;
            long s = row.Value<long>("startAddress"), bits = row.Value<long>("lengthBits");
            if (s < 0 || bits <= 0 || s > int.MaxValue || bits > int.MaxValue) return false;
            long b = (bits + 7) / 8;
            if (s + b - 1 > int.MaxValue) return false;
            start = (int)s; bytes = (int)b;
            return true;
        }

        private static string[] Owners(JObject row) => (row["owners"] as JArray ?? new JArray()).Values<string>().ToArray();

        /// <summary>Two owner sets may share an address area: either is unresolved, or they share a PLC.</summary>
        internal static bool Related(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b) => a.Count == 0 || b.Count == 0 || a.Intersect(b, StringComparer.Ordinal).Any();

        /// <summary>Every pair of band rows that conflict (DeviceIdentityRules.Overlaps over the band with itself).</summary>
        internal static JArray Overlaps(JArray band) => DeviceIdentityRules.Overlaps(band, new JArray(), new HashSet<string>(StringComparer.Ordinal));

        /// <summary>Occupied byte intervals of one I/O type, merged: { start, end (inclusive), bytes, ranges }.</summary>
        internal static JArray Bands(JArray band, string ioType)
        {
            var result = new JArray();
            JObject current = null;
            foreach (var row in band.OfType<JObject>().Where(row => row.Value<string>("ioType") == ioType).OrderBy(row => row.Value<int>("startAddress")))
            {
                int start = row.Value<int>("startAddress"), end = row.Value<int>("endAddress");
                if (current != null && start <= current.Value<int>("end") + 1)
                {
                    current["end"] = Math.Max(current.Value<int>("end"), end);
                    current["ranges"] = current.Value<int>("ranges") + 1;
                    current["bytes"] = current.Value<int>("end") - current.Value<int>("start") + 1;
                    continue;
                }
                current = new JObject { ["start"] = start, ["end"] = end, ["bytes"] = end - start + 1, ["ranges"] = 1 };
                result.Add(current);
            }
            return result;
        }

        internal static long Align(long value, int alignment) => alignment <= 1 ? value : (value + alignment - 1) / alignment * alignment;

        /// <summary>
        /// The lowest start s with s % alignment == 0, searchStart &lt;= s and s + size - 1 &lt;= searchEnd whose bytes overlap no occupied
        /// interval (start, bytes); null when there is none.
        /// </summary>
        internal static int? FirstFree(IEnumerable<(int Start, int Bytes)> occupied, int size, int alignment, int searchStart, int searchEnd)
        {
            if (size <= 0) throw new BridgeException("InvalidRequest", "A free range needs a positive size.");
            var intervals = occupied.Where(interval => interval.Bytes > 0).OrderBy(interval => interval.Start).ToArray();
            long candidate = Align(searchStart, alignment);
            while (candidate + size - 1 <= searchEnd)
            {
                long end = candidate + size;
                long blocked = -1;
                foreach (var interval in intervals)
                    if (interval.Start < end && candidate < (long)interval.Start + interval.Bytes) blocked = Math.Max(blocked, (long)interval.Start + interval.Bytes);
                if (blocked < 0) return (int)candidate;
                candidate = Align(blocked, alignment);
            }
            return null;
        }

        // ---------------------------------------------------------------- plan (read-only)

        internal sealed class PlanRequest
        {
            internal string[] Drives = Array.Empty<string>();
            internal int? InputBytes, OutputBytes;
            internal int Alignment = 1, SearchStart, SearchEnd = DefaultSearchEnd;
            /// <summary>The selected PLC's software path (plcPath), or null for the drives' own owners.</summary>
            internal string Owner;
        }

        internal static PlanRequest ParsePlan(JObject args)
        {
            var request = new PlanRequest();
            if (args["driveHardwarePaths"] != null && args["driveHardwarePaths"].Type != JTokenType.Null)
            {
                if (!(args["driveHardwarePaths"] is JArray drives) || drives.Count > MaxDrives || drives.Any(token => token.Type != JTokenType.String || !((string)token).StartsWith("/projects/", StringComparison.Ordinal)))
                    throw new BridgeException("InvalidRequest", "driveHardwarePaths must list up to " + MaxDrives + " exact device or drive item paths (device_inventory, drive_observe).");
                request.Drives = drives.Values<string>().ToArray();
                var repeated = request.Drives.GroupBy(path => path, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
                if (repeated != null) throw new BridgeException("InvalidRequest", "driveHardwarePaths lists " + repeated.Key + " more than once.");
            }
            request.InputBytes = OptionalInteger(args, "requestedInputBytes", 1, 65536);
            request.OutputBytes = OptionalInteger(args, "requestedOutputBytes", 1, 65536);
            request.Alignment = OptionalInteger(args, "alignment", 1, 4096) ?? 1;
            if ((request.Alignment & (request.Alignment - 1)) != 0) throw new BridgeException("InvalidRequest", "alignment must be a power of two from 1 to 4096 bytes.");
            request.SearchStart = OptionalInteger(args, "searchStart", 0, int.MaxValue) ?? 0;
            request.SearchEnd = OptionalInteger(args, "searchEnd", 0, int.MaxValue) ?? DefaultSearchEnd;
            if (request.SearchEnd < request.SearchStart) throw new BridgeException("InvalidRequest", "searchEnd must not be below searchStart.");
            return request;
        }

        private static int? OptionalInteger(JObject args, string name, int min, int max)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Integer || token.Value<long>() < min || token.Value<long>() > max)
                throw new BridgeException("InvalidRequest", name + " must be an integer from " + min + " to " + max + ".");
            return token.Value<int>();
        }

        /// <summary>The telegram band rows of one selected drive (by device path or drive item path), in band order of their keys.</summary>
        private static List<JObject> DriveRows(JArray band, string path) => band.OfType<JObject>()
            .Where(row => row.Value<string>("source") == TelegramSource && (row.Value<string>("devicePath") == path || row.Value<string>("hardwarePath") == path))
            .OrderBy(row => row.Value<string>("hardwarePath"), StringComparer.Ordinal).ThenBy(row => row.Value<string>("key"), StringComparer.Ordinal).ToList();

        /// <summary>
        /// The plan over a band: overlaps; and for the selected drives, per I/O type, a free range of the requested size (default: the
        /// drives' ranges packed at the alignment, in the listed order) and the planned start of every telegram address in it.
        /// Ranges of the selected drives do not occupy the search (they move); ranges of other PLCs (resolved owners, none shared)
        /// do not either. moves lists every address whose planned start differs, in the drive_address_band_move row shape.
        /// </summary>
        internal static JObject Plan(JArray band, PlanRequest request)
        {
            var overlaps = Overlaps(band);
            var selected = new List<JObject>();
            foreach (string path in request.Drives)
            {
                var rows = DriveRows(band, path);
                if (rows.Count == 0) throw new BridgeException("InvalidRequest", "driveHardwarePaths names " + path + ", which has no Startdrive telegram address in the band (an exact device or drive item path of a drive on an IO system).");
                foreach (var row in rows) if (!selected.Any(known => known.Value<string>("key") == row.Value<string>("key"))) selected.Add(row);
            }
            var selectedKeys = new HashSet<string>(selected.Select(row => row.Value<string>("key")), StringComparer.Ordinal);
            string[] owners = request.Owner != null ? new[] { request.Owner } : selected.SelectMany(Owners).Distinct(StringComparer.Ordinal).ToArray();
            var proposal = new JObject { ["alignment"] = request.Alignment, ["searchStart"] = request.SearchStart, ["searchEnd"] = request.SearchEnd, ["owners"] = new JArray(owners) };
            var layout = new JArray(); var moves = new JArray();
            bool complete = true;
            foreach (string io in IoTypes)
            {
                var rows = selected.Where(row => row.Value<string>("ioType") == io).ToList();
                int? requested = io == "Input" ? request.InputBytes : request.OutputBytes;
                var offsets = new List<long>(); long span = 0;
                foreach (var row in rows) { long at = Align(span, request.Alignment); offsets.Add(at); span = at + row.Value<int>("lengthBytes"); }
                var entry = new JObject { ["packedBytes"] = span, ["requestedBytes"] = requested.HasValue ? (JToken)requested.Value : JValue.CreateNull() };
                proposal[io] = entry;
                if (requested.HasValue && requested.Value < span)
                    throw new BridgeException("InvalidRequest", "requested" + io + "Bytes " + requested.Value + " is smaller than the " + span + " bytes the selected drives' " + io + " ranges need at alignment " + request.Alignment + ".");
                int size = (int)Math.Max(span, requested ?? 0);
                if (size == 0) { entry["status"] = "notRequested"; continue; }
                var occupied = band.OfType<JObject>().Where(row => row.Value<string>("ioType") == io && !selectedKeys.Contains(row.Value<string>("key")) && Related(owners, Owners(row)))
                    .Select(row => (row.Value<int>("startAddress"), row.Value<int>("lengthBytes"))).ToArray();
                int? start = FirstFree(occupied, size, request.Alignment, request.SearchStart, request.SearchEnd);
                entry["size"] = size;
                if (start == null)
                {
                    entry["status"] = "noFreeRange";
                    entry["reason"] = "No " + size + "-byte " + io + " range at alignment " + request.Alignment + " between " + request.SearchStart + " and " + request.SearchEnd + " is free of the other ranges.";
                    complete = false; continue;
                }
                entry["status"] = "found"; entry["start"] = start.Value; entry["end"] = start.Value + size - 1;
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    int planned = (int)(start.Value + offsets[i]);
                    var line = new JObject { ["key"] = row["key"].DeepClone(), ["devicePath"] = row["devicePath"].DeepClone(), ["hardwarePath"] = row["hardwarePath"].DeepClone(), ["telegram"] = row["telegram"].DeepClone(),
                        ["address"] = row["address"].DeepClone(), ["ioType"] = io, ["lengthBits"] = row["lengthBits"].DeepClone(), ["currentStartAddress"] = row["startAddress"].DeepClone(), ["plannedStartAddress"] = planned,
                        ["moves"] = planned != row.Value<int>("startAddress") };
                    layout.Add(line);
                    if (planned == row.Value<int>("startAddress")) continue;
                    var move = new JObject { ["hardwarePath"] = row["hardwarePath"].DeepClone() };
                    if (row[DriveObjectRules.Number]?.Type == JTokenType.Integer) move[DriveObjectRules.Number] = row[DriveObjectRules.Number].DeepClone();
                    else move[DriveObjectRules.Index] = row[DriveObjectRules.Index].DeepClone();
                    move["telegram"] = row["telegram"].DeepClone(); move["address"] = row["address"].DeepClone();
                    move["expectedStartAddress"] = row["startAddress"].DeepClone(); move["startAddress"] = planned;
                    moves.Add(move);
                }
            }
            var conflictingDrives = new JArray(overlaps.OfType<JObject>().SelectMany(row => new[] { row.Value<string>("devicePath"), DeviceOfOther(band, row) })
                .Where(path => path != null && band.OfType<JObject>().Any(r => r.Value<string>("source") == TelegramSource && r.Value<string>("devicePath") == path)).Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal));
            return new JObject
            {
                ["overlaps"] = overlaps,
                ["conflictingDrives"] = conflictingDrives,
                ["selected"] = new JArray(selected.Select(row => row["key"].DeepClone())),
                ["proposal"] = proposal,
                ["layout"] = layout,
                ["moves"] = moves,
                // A ready drive_address_band_move payload only when every requested range was found and something moves; the caller
                // adds acceptAddressChange (and acknowledgedTags, which prepare lists) after reviewing it.
                ["changePayload"] = complete && moves.Count != 0 ? new JObject { ["moves"] = moves.DeepClone() } : null,
            };
        }

        // The device of the other side of an overlap row (otherPath is an item path or a drive item path).
        private static string DeviceOfOther(JArray band, JObject overlap)
        {
            string other = overlap.Value<string>("otherPath");
            return band.OfType<JObject>().FirstOrDefault(row => row.Value<string>("path") == other)?.Value<string>("devicePath") ?? DeviceCopyRules.DevicePathOf(other);
        }

        // ---------------------------------------------------------------- move (change kind)

        internal sealed class Move
        {
            internal int Index; internal string HardwarePath, HandleName, Telegram, Address; internal long HandleValue; internal int Expected, Start;
            internal string Key => TelegramKey(HardwarePath, HandleName == DriveObjectRules.Number ? "DO" + HandleValue.ToString(CultureInfo.InvariantCulture) : "DO@" + HandleValue.ToString(CultureInfo.InvariantCulture), Telegram, Address);
            internal JObject Payload() => new JObject { ["hardwarePath"] = HardwarePath, [HandleName] = HandleValue };
        }

        internal sealed class MoveRequest { internal List<Move> Moves = new List<Move>(); internal JArray AcknowledgedTags; }

        internal static MoveRequest ParseMove(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var unknown = payload.Properties().FirstOrDefault(property => Array.IndexOf(MoveFields, property.Name) < 0);
            if (unknown != null) throw new BridgeException("InvalidRequest", Kind + " accepts moves, acceptAddressChange and acknowledgedTags; unknown field: " + unknown.Name + ".");
            if (!(payload["moves"] is JArray rows) || rows.Count < 1 || rows.Count > MaxMoves)
                throw new BridgeException("InvalidRequest", "moves must list 1.." + MaxMoves + " telegram start address moves {hardwarePath, driveObjectNumber or driveObjectIndex, telegram, address, expectedStartAddress, startAddress}.");
            var request = new MoveRequest();
            for (int i = 0; i < rows.Count; i++)
            {
                string at = "moves[" + i + "]";
                if (!(rows[i] is JObject row)) throw new BridgeException("InvalidRequest", at + " must be an object.");
                var extra = row.Properties().FirstOrDefault(property => Array.IndexOf(MoveRowFields, property.Name) < 0);
                if (extra != null) throw new BridgeException("InvalidRequest", at + " has an unknown field: " + extra.Name + ".");
                string path = row["hardwarePath"]?.Type == JTokenType.String ? (string)row["hardwarePath"] : null;
                if (path == null || path.Length > 4096 || !path.StartsWith("/projects/", StringComparison.Ordinal))
                    throw new BridgeException("InvalidRequest", at + ".hardwarePath must be the drive item path drive_observe reports.");
                string handle;
                try { handle = DriveObjectRules.Handle(row); }
                catch (BridgeException error) { throw new BridgeException(error.Code, at + ": " + error.Message); }
                string telegram = row["telegram"]?.Type == JTokenType.String ? (string)row["telegram"] : null;
                if (telegram == null || !TelegramId.IsMatch(telegram)) throw new BridgeException("InvalidRequest", at + ".telegram must be a telegram id as drive_observe reports it (MainTelegram, SupplementaryTelegram#2).");
                if (telegram.StartsWith("SafetyTelegram", StringComparison.Ordinal))
                    throw new BridgeException("SafetyBoundary", at + " moves a PROFIsafe telegram; its addresses belong to the safety workflow and are never moved here. Nothing was written.");
                string address = row["address"]?.Type == JTokenType.String ? (string)row["address"] : null;
                if (address == null || !AddressId.IsMatch(address)) throw new BridgeException("InvalidRequest", at + ".address must be Input or Output (Input#2 for a second range), as drive_observe reports it.");
                int expected = Integer(row, "expectedStartAddress", at), start = Integer(row, "startAddress", at);
                if (expected == start) throw new BridgeException("InvalidRequest", at + ".startAddress equals expectedStartAddress; nothing would move.");
                var move = new Move { Index = i, HardwarePath = path, HandleName = handle, HandleValue = row.Value<long>(handle), Telegram = telegram, Address = address, Expected = expected, Start = start };
                if (request.Moves.Any(known => known.Key == move.Key)) throw new BridgeException("InvalidRequest", at + " moves " + move.Key + ", which an earlier row already moves.");
                request.Moves.Add(move);
            }
            // Every move changes PLC-side I/O addresses: only an explicit acceptance admits it.
            if (payload["acceptAddressChange"]?.Type != JTokenType.Boolean || !payload.Value<bool>("acceptAddressChange"))
                throw new BridgeException("AddressChangeNotAccepted", Kind + " moves " + request.Moves.Count + " telegram address range(s); programs, tags and HMI connections on the old addresses keep them. Review the plan and prepare again with acceptAddressChange: true.");
            if (payload["acknowledgedTags"] != null)
            {
                if (!(payload["acknowledgedTags"] is JArray tags) || tags.Any(tag => tag.Type != JTokenType.String)) throw new BridgeException("InvalidRequest", "acknowledgedTags must be an array of PLC tag paths.");
                request.AcknowledgedTags = tags;
            }
            return request;
        }

        private static int Integer(JObject row, string name, string at)
        {
            var token = row[name];
            if (token?.Type != JTokenType.Integer || token.Value<long>() < 0 || token.Value<long>() > int.MaxValue) throw new BridgeException("InvalidRequest", at + "." + name + " must be a nonnegative Int32 byte address.");
            return token.Value<int>();
        }

        /// <summary>
        /// Matches every move to its band row and checks its current start (ExpectedValueMismatch at prepare, PreviewStale at apply).
        /// Returns the planned rows (the band row at its new start, with currentStartAddress, index and order fields) in payload
        /// order and, in others, every band row that does not move.
        /// </summary>
        internal static List<JObject> Planned(JArray band, MoveRequest request, bool apply, out JArray others)
        {
            var byKey = band.OfType<JObject>().Where(row => row.Value<string>("source") == TelegramSource).ToDictionary(row => row.Value<string>("key"), StringComparer.Ordinal);
            var planned = new List<JObject>();
            foreach (var move in request.Moves)
            {
                string at = "moves[" + move.Index + "]";
                if (!byKey.TryGetValue(move.Key, out var row))
                {
                    var host = band.OfType<JObject>().FirstOrDefault(candidate => candidate.Value<string>("source") == TelegramSource && candidate.Value<string>("hardwarePath") == move.HardwarePath);
                    if (host != null && host[move.HandleName] == null)
                        throw new BridgeException("DriveObjectHandleMismatch", at + ": the drive objects of " + move.HardwarePath + " are addressed by " + (move.HandleName == DriveObjectRules.Number ? DriveObjectRules.Index : DriveObjectRules.Number) + ", as drive_observe reports.");
                    throw new BridgeException("ObjectNotFound", at + ": no telegram address " + move.Telegram + "/" + move.Address + " with a start address on drive object " + move.HandleName + " " + move.HandleValue + " of " + move.HardwarePath +
                        " (ids as drive_observe reports them; the drive must be on an IO system so its telegram has an address). Nothing was written.");
                }
                if (row.Value<int>("startAddress") != move.Expected)
                    throw new BridgeException(apply ? "PreviewStale" : "ExpectedValueMismatch", at + ": " + move.Key + " starts at " + row.Value<int>("startAddress") + ", not at expectedStartAddress " + move.Expected + ". Nothing was written.",
                        new JObject { ["key"] = move.Key, ["currentStartAddress"] = row["startAddress"].DeepClone() });
                var next = (JObject)row.DeepClone();
                next["index"] = move.Index;
                next["currentStartAddress"] = move.Expected;
                next["startAddress"] = move.Start;
                next["endAddress"] = move.Start + row.Value<int>("lengthBytes") - 1;
                if ((long)move.Start + row.Value<int>("lengthBytes") - 1 > int.MaxValue) throw new BridgeException("InvalidRequest", at + ".startAddress leaves the Int32 byte address range.");
                planned.Add(next);
            }
            var moved = new HashSet<string>(planned.Select(row => row.Value<string>("key")), StringComparer.Ordinal);
            others = new JArray(band.OfType<JObject>().Where(row => !moved.Contains(row.Value<string>("key"))).Select(row => row.DeepClone()));
            return planned;
        }

        /// <summary>Planned ranges that overlap a range that stays, or each other (AddressBandConflict, nothing written).</summary>
        internal static void RequireNoConflicts(List<JObject> planned, JArray others, bool apply)
        {
            var conflicts = DeviceIdentityRules.Overlaps(new JArray(planned.Select(row => row.DeepClone())), others, new HashSet<string>(StringComparer.Ordinal));
            if (conflicts.Count == 0) return;
            var first = (JObject)conflicts[0];
            throw new BridgeException("AddressBandConflict", conflicts.Count + " planned telegram range(s) overlap configured I/O" + (apply ? " at apply (re-verification)" : "") + ", first " + first.Value<string>("range") + " of " + first.Value<string>("devicePath") +
                " at " + first.Value<int>("startAddress") + " with " + first.Value<string>("otherPath") + " " + (first.Value<string>("otherRange") ?? "") + " at " + first.Value<int>("otherStartAddress") +
                ". Nothing was written. Choose a free range (drive_io_address_band_plan) or move the other range first.", new JObject { ["conflicts"] = conflicts });
        }

        /// <summary>
        /// The order of the writes: repeatedly the first remaining move (payload order) whose new bytes overlap no other remaining
        /// move's current bytes of the same I/O type, so no write ever lands on a range that has not left yet ("move the conflicting
        /// drives first"). A cycle (two ranges trading places) has no such order and refuses with AddressBandConflict.
        /// Returns positions into planned.
        /// </summary>
        internal static List<int> WriteOrder(IReadOnlyList<JObject> planned)
        {
            var remaining = Enumerable.Range(0, planned.Count).ToList();
            var order = new List<int>();
            bool Blocks(JObject mover, JObject stayer)
            {
                if (mover.Value<string>("ioType") != stayer.Value<string>("ioType")) return false;
                long start = mover.Value<int>("startAddress"), end = start + mover.Value<int>("lengthBytes");
                long other = stayer.Value<int>("currentStartAddress"), otherEnd = other + stayer.Value<int>("lengthBytes");
                return start < otherEnd && other < end;
            }
            while (remaining.Count != 0)
            {
                int pick = -1;
                foreach (int i in remaining) if (remaining.All(j => j == i || !Blocks(planned[i], planned[j]))) { pick = i; break; }
                if (pick < 0)
                {
                    var cycle = remaining.Select(i => planned[i]).ToArray();
                    throw new BridgeException("AddressBandConflict", "The moves " + string.Join(", ", cycle.Select(row => "moves[" + row.Value<int>("index") + "]")) +
                        " each land on a range another of them still occupies (a cycle), so no write order keeps the band free of overlaps. Nothing was written. Move one of them to a free range first, in its own change.",
                        new JObject { ["cycle"] = new JArray(cycle.Select(row => row["key"].DeepClone())) });
                }
                order.Add(pick);
                remaining.Remove(pick);
            }
            return order;
        }

        /// <summary>Every PLC tag on an old or new range of a move must be listed in acknowledgedTags (exactly); the tags are reported, never changed.</summary>
        internal static void RequireTagDecision(MoveRequest request, JArray tags)
        {
            if (tags.Count != 0 && !HardwareEngineeringRules.TagsAcknowledged(tags, request.AcknowledgedTags))
                throw new BridgeException("AddressReferenced", tags.Count + " PLC tag(s) use an old or new address of the moved telegram ranges, first " + tags[0].Value<string>("path") + " (" + tags[0].Value<string>("logicalAddress") +
                    "). Prepare again with acknowledgedTags listing exactly these tag paths; the tags are reported, never changed. Nothing was written.", new JObject { ["referencedTags"] = tags.DeepClone() });
            if (tags.Count == 0 && request.AcknowledgedTags != null && request.AcknowledgedTags.Count != 0)
                throw new BridgeException("AddressReferenced", "acknowledgedTags lists tags, but no PLC tag uses an old or new address of the moved ranges; list exactly the referenced tags (none). Nothing was written.", new JObject { ["referencedTags"] = new JArray() });
        }

        /// <summary>Per move in write order: moved (before the failure), failed (the one that threw) or skipped. failedAt -1: none failed.</summary>
        internal static JArray Outcomes(IReadOnlyList<JObject> planned, IReadOnlyList<int> order, int completed, int failedAt)
        {
            var rows = new JArray();
            for (int step = 0; step < order.Count; step++)
            {
                var row = planned[order[step]];
                rows.Add(new JObject { ["step"] = step, ["index"] = row["index"].DeepClone(), ["key"] = row["key"].DeepClone(), ["devicePath"] = row["devicePath"].DeepClone(),
                    ["from"] = row["currentStartAddress"].DeepClone(), ["to"] = row["startAddress"].DeepClone(),
                    ["outcome"] = step < completed ? "moved" : step == failedAt ? "failed" : "skipped" });
            }
            return rows;
        }

        /// <summary>
        /// The band read back after the writes against the band before: every moved range at its new start with its length and
        /// I/O type, every other range exactly where it was, no range appeared or disappeared. Returns the mismatches.
        /// </summary>
        internal static JArray ReadbackMismatches(JArray before, JArray after, IReadOnlyList<JObject> planned)
        {
            var mismatches = new JArray();
            var expected = before.OfType<JObject>().ToDictionary(row => row.Value<string>("key"), row => (JObject)row.DeepClone(), StringComparer.Ordinal);
            foreach (var row in planned) if (expected.TryGetValue(row.Value<string>("key"), out var target)) target["startAddress"] = row["startAddress"].DeepClone();
            var observed = after.OfType<JObject>().ToDictionary(row => row.Value<string>("key"), StringComparer.Ordinal);
            foreach (var key in expected.Keys.Union(observed.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                expected.TryGetValue(key, out var x); observed.TryGetValue(key, out var y);
                string Text(JObject row) => row == null ? null : row.Value<string>("ioType") + "@" + row.Value<int>("startAddress") + "+" + row.Value<int>("lengthBits");
                if (Text(x) == Text(y)) continue;
                mismatches.Add(new JObject { ["key"] = key, ["expected"] = Text(x), ["observed"] = Text(y),
                    ["change"] = x == null ? "appeared" : y == null ? "disappeared" : planned.Any(row => row.Value<string>("key") == key) ? "movedElsewhere" : "unexpectedChange" });
            }
            return mismatches;
        }
    }
}
