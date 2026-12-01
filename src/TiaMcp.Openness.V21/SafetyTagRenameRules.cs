#nullable disable
using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // The generic edits of a safety-program tag, asked for with safetyAcknowledged=true on a single tag_set: a rename of a safety
    // tag (Name alone), or an address change of a tag the safety program uses (LogicalAddress alone) to the user data of an F-module
    // the F-PLC owns (SafetyIoRules.AddressTargetRefusal). The data type, deletion and every item of a batch stay excluded.
    internal static class SafetyTagRenameRules
    {
        internal const string RouteRename = "rename";
        internal const string RouteAddress = "address";

        /// <summary>True when the payload asks for a safety-tag edit. Refuses the flag on any other kind and any value but true.</summary>
        internal static bool Requested(string kind, JObject payload)
        {
            if (payload?["safetyAcknowledged"] == null) return false;
            if (kind != "tag_set")
                throw new BridgeException("InvalidRequest", "safetyAcknowledged applies to a single tag_set that renames a safety tag or changes the address of a tag the safety program uses; " + kind + " does not take it.");
            if (payload["safetyAcknowledged"].Type != JTokenType.Boolean || !payload.Value<bool>("safetyAcknowledged"))
                throw new BridgeException("InvalidRequest", "safetyAcknowledged must be true, or be omitted for a standard tag.");
            return true;
        }

        /// <summary>The safety-tag edit the attributes ask for: Name alone renames, LogicalAddress alone moves the tag. Anything else is refused.</summary>
        internal static string Route(JObject attributes)
        {
            if (attributes != null && attributes.Count == 1 && attributes["Name"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace(attributes.Value<string>("Name"))) return RouteRename;
            if (attributes != null && attributes.Count == 1 && attributes["LogicalAddress"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace(attributes.Value<string>("LogicalAddress"))) return RouteAddress;
            throw new BridgeException("SafetyBoundary", "A safety-program tag takes one edit at a time: attributes must contain Name alone (a rename) or LogicalAddress alone (an address change into F-I/O user data). " +
                (attributes?.Properties().Select(p => p.Name).FirstOrDefault(name => name != "Name" && name != "LogicalAddress") is string other ? other + " stays excluded." : "Give the new Name or LogicalAddress, not both."));
        }

        /// <summary>A safety tag can only be renamed: attributes must hold Name and nothing else.</summary>
        internal static void RequireNameOnly(JObject attributes)
        {
            if (attributes == null || attributes.Count != 1 || attributes["Name"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(attributes.Value<string>("Name")))
                throw new BridgeException("SafetyBoundary", "A safety tag can only be renamed: attributes must contain Name and nothing else. " +
                    (attributes?.Properties().Select(p => p.Name).FirstOrDefault(name => name != "Name") is string other ? other + " stays excluded." : "Give the new Name."));
        }

        /// <summary>Why an address change cannot take a tag, or null: a safety tag, or a standard tag that a readable user F-block
        /// uses. A standard tag no readable F-block names is refused; with unread F-blocks the refusal says so.</summary>
        internal static string AddressTagRefusal(string memberName, bool isSafety, int usingBlocks, string[] unreadBlocks)
        {
            if (isSafety || usingBlocks > 0) return null;
            return "safetyAcknowledged with LogicalAddress moves a tag the safety program uses, and no user F-block reads or writes " + memberName +
                (unreadBlocks != null && unreadBlocks.Length > 0 ? " (unread F-blocks: " + string.Join(", ", unreadBlocks) + ", so a use there is not established)" : "") + ". Omit safetyAcknowledged for a standard tag.";
        }

        /// <summary>The address readback of a moved safety-program tag: on the new address, a safety tag, with the same data type.</summary>
        internal static string AddressReadbackRefusal(string expectedAddress, string expectedDataType, string address, string dataType, bool isSafety)
        {
            if (!string.Equals(address, expectedAddress, StringComparison.Ordinal)) return "The tag reads back at " + (address ?? "no address") + ", not " + expectedAddress + ".";
            if (!string.Equals(dataType, expectedDataType, StringComparison.Ordinal)) return "The tag's data type changed from " + expectedDataType + " to " + dataType + ".";
            if (!isSafety) return "The tag at " + address + " is not a safety tag after the move; TIA does not treat the address as F-I/O user data.";
            return null;
        }
    }
}
