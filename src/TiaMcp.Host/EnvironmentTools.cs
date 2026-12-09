using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

public sealed partial class TiaTools
{
    [McpServerTool(Name = "openness_installations", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List the Openness installations on this machine from the registry (both views): per TIA version the API directory, family (modular Siemens.Engineering.Base or monolith Siemens.Engineering), assembly and file versions and compile completeness; apiDirectoryCandidates for --api-dir; running Portal processes and whether a registered API lies in their installation; and hostConfiguration: whether this Host's --tia-version/--api-dir are valid (valid, reasonCode, reason). Loads no Siemens assembly, starts no worker and never starts or attaches to TIA.")]
    public CallToolResult OpennessInstallationsReport() => ToolResult.Of(Core.OpennessInstallations.Report(options.TiaVersion, options.ApiDirectory, options.WorkerPath));
}
