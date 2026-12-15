#nullable enable
namespace TiaMcp.Openness.V21;
internal sealed class BridgeException(string code, string message, Newtonsoft.Json.Linq.JObject? details = null) : Exception(message)
{
    internal string Code { get; } = code;
    internal Newtonsoft.Json.Linq.JObject? Details { get; } = details;
}
