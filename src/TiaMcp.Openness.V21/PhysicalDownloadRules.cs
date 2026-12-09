#nullable disable
namespace TiaMcp.Openness.V21
{
    // How a real-PLC download answers each question TIA asks. Pure, so every answer is unit-tested. Anything not listed, or
    // anything that needs an acknowledgement the caller did not give, returns null with a refusal code and stops the download.
    internal static class PhysicalDownloadRules
    {
        internal static string Selection(string type, bool allowStop, bool allowReinitialize, bool startAfterDownload, out string refusal)
        {
            refusal = null;
            switch (type)
            {
                case "ConsistentBlocksDownload": return "ConsistentDownload";
                case "AlarmTextLibrariesDownload": return "ConsistentDownload";
                case "UserManagementDownload": return "KeepOnlineUserManagementData";
                case "DataBlockReinitializationOrKeepActualValues":
                    // Keeping actual values never needs a stop; reinitializing does, and needs both acknowledgements.
                    return allowReinitialize && allowStop ? "StopPlcAndReinitialize" : "KeepActualValues";
                case "DataBlockReinitialization":
                    if (allowReinitialize && allowStop) return "StopPlcAndReinitialize";
                    refusal = "ReinitializeNotAcknowledged"; return null;
                case "StopModules":
                    if (allowStop) return "StopAll";
                    refusal = "StopNotAcknowledged"; return null;
                case "StartModules": return startAfterDownload ? "StartModule" : "NoAction";
                case "PlcMasterSecretPassword":
                    refusal = "PhysicalAuthenticationRequired"; return null;
                default:
                    refusal = "UnsupportedDownloadConfiguration"; return null;
            }
        }

        // Stages at which a real-target route has started to connect; a failure before them never reached the target.
        private static readonly string[] ConnectingStages = { "goOnline", "compareToOnline", "stationUpload", "download" };

        // Field finding of 20 November (docs/TODO.md, open; not reproduced on an owned PLC): a physical download failed after the
        // TLS handshake without TIA raising TlsVerificationConfiguration, while the TIA Portal editor asked for the certificate. When
        // a connection was attempted and no online challenge was observed, the refusal says so; trustedCertificateSha256 could then
        // not take effect. Null when a challenge was observed or nothing connected.
        internal static string NoChallengeNote(string stage, int observedChallenges) =>
            observedChallenges == 0 && System.Array.IndexOf(ConnectingStages, stage) >= 0
                ? "TIA raised no online challenge (no TLS certificate question) before this failure, so trustedCertificateSha256 could not take effect. " +
                  "A field report of 20 November saw a physical download end this way although the TIA Portal editor asked for the certificate of the same PLC; " +
                  "that finding is open and not reproduced on an owned PLC (docs/TODO.md). Check the connection to this device in the TIA Portal."
                : null;

        internal static string Remedy(string refusal)
        {
            switch (refusal)
            {
                case "StopNotAcknowledged": return "the PLC must stop for this download. Repeat with acknowledgeStop:true only if stopping it is safe.";
                case "ReinitializeNotAcknowledged": return "data blocks must be reinitialized, which resets their actual values and stops the PLC. Repeat with acknowledgeReinitialize:true and acknowledgeStop:true only if that is safe.";
                case "PhysicalAuthenticationRequired": return "the PLC's configuration is protected by a password, which this route never supplies. Download from the TIA Portal.";
                default: return "this route does not answer it. Download from the TIA Portal.";
            }
        }
    }
}
