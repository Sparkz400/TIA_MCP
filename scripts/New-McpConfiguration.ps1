<#
.SYNOPSIS
Writes the MCP client configuration (JSON on stdout) that starts a release bundle or a developer checkout's Debug build.

.DESCRIPTION
-BundlePath: the server runs the bundle's scripts/Start-TiaMcp.ps1, locally or through OpenSSH (-SshHost).

-CheckoutPath: the server runs the checkout's Debug Host (src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe)
directly, with explicit --worker and --sim-worker paths of the checkout's Debug workers, --artifacts (default: the
checkout's artifacts directory, as the Host itself uses) and --timeout-seconds. A Debug worker build registers itself in
the Openness AllowList (scripts/Register-DevOpennessWorker.ps1, after its one-time elevated -Grant), so a rebuild needs
neither Package.ps1 nor Setup-TiaMcp.ps1. Unpackaged and unverified: for development, never for production. Local only;
not with -SshHost, -StrictBundle, -SessionMode or -ConnectTimeoutSeconds. Missing builds are reported as warnings.
See docs/guides/deployment.md#developer-checkout-route.
#>
[CmdletBinding(DefaultParameterSetName='Bundle')]
param(
    [Parameter(Mandatory=$true, ParameterSetName='Bundle')][string]$BundlePath,
    [Parameter(Mandatory=$true, ParameterSetName='Checkout')][string]$CheckoutPath,
    [Parameter(ParameterSetName='Bundle')][string]$SshHost,
    [string]$ArtifactsDirectory,
    [string]$TiaApiDirectory,
    [string]$SimulatorApiDirectory,
    [string]$GitExecutable,
    [string]$UaClientIdentity,
    [ValidatePattern('^[a-z]+(,[a-z]+)*$')][string]$Toolsets,
    [Parameter(ParameterSetName='Bundle')][ValidateSet('Direct','InteractiveUser')][string]$SessionMode = 'Direct',
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 300,
    [Parameter(ParameterSetName='Bundle')][ValidateRange(1,120)][int]$ConnectTimeoutSeconds = 15,
    [Parameter(ParameterSetName='Bundle')][switch]$StrictBundle,
    [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string]$ServerName = 'tia-v21',
    # Opt in to safety-program writes (Host --enable-safety-changes); off by default.
    [switch]$EnableSafetyChanges
)
$ErrorActionPreference = 'Stop'
if ($PSBoundParameters.ContainsKey('UaClientIdentity') -and $UaClientIdentity -cnotmatch '^(default|[0-9a-f]{32})$') { throw 'UaClientIdentity must be default or 32 lowercase hexadecimal characters.' }
function Assert-WindowsPath([string]$Path, [string]$Label) {
    if (-not ($Path -match '^[A-Za-z]:[\\/]' -or $Path -match '^\\\\[^\\/?\.][^\\/]*[\\/][^\\/]+([\\/]|$)') -or
        $Path -match '[\x00-\x1f"<>|?*]' -or $Path.Substring(2).Contains(':') -or
        @($Path -split '[\\/]' | Where-Object { $_ -eq '.' -or $_ -eq '..' -or ($_ -and ($_ -match '[. ]$')) }).Count -gt 0) {
        throw "$Label must be a fully qualified Windows path without device syntax, traversal, alternate streams, control characters or invalid filename characters."
    }
}
foreach ($override in @(@{value=$ArtifactsDirectory; name='ArtifactsDirectory'}, @{value=$TiaApiDirectory; name='TiaApiDirectory'}, @{value=$SimulatorApiDirectory; name='SimulatorApiDirectory'}, @{value=$GitExecutable; name='GitExecutable'})) {
    if ($override.value) { Assert-WindowsPath $override.value $override.name }
}
if ($PSCmdlet.ParameterSetName -eq 'Checkout') {
    # The developer route: the checkout's own Debug Host and workers, started directly. The Host reads every option itself,
    # so this needs no launcher; paths are explicit so a worktree's or another checkout's builds are never picked up instead.
    Assert-WindowsPath $CheckoutPath 'CheckoutPath'
    $root = [IO.Path]::GetFullPath($CheckoutPath).TrimEnd('\','/')
    if (-not (Test-Path -LiteralPath (Join-Path $root 'TiaMcp.slnx') -PathType Leaf)) { throw 'CheckoutPath must be the root of a TIA MCP checkout (the folder that holds TiaMcp.slnx).' }
    $hostExecutable = $root + '\src\TiaMcp.Host\bin\Debug\net10.0-windows\TiaMcp.Host.exe'
    $engineeringWorker = $root + '\src\TiaMcp.Openness.V21\bin\Debug\net48\TiaMcp.Openness.V21.exe'
    $simulatorWorker = $root + '\src\TiaMcp.Simulator.V8\bin\Debug\net48\TiaMcp.Simulator.V8.exe'
    foreach ($built in @($hostExecutable, $engineeringWorker, $simulatorWorker)) {
        if (-not (Test-Path -LiteralPath $built -PathType Leaf)) { Write-Warning "Not built yet: $built. Run scripts\Build.ps1 (Debug) in the checkout before the client starts the server." }
    }
    $hostArguments = @('--worker', $engineeringWorker, '--sim-worker', $simulatorWorker,
        '--artifacts', $(if ($ArtifactsDirectory) { $ArtifactsDirectory } else { $root + '\artifacts' }), '--timeout-seconds', $TimeoutSeconds.ToString())
    if ($Toolsets) { $hostArguments += @('--toolsets', $Toolsets) }
    if ($EnableSafetyChanges) { $hostArguments += '--enable-safety-changes' }
    if ($TiaApiDirectory) { $hostArguments += @('--api-dir', $TiaApiDirectory) }
    if ($SimulatorApiDirectory) { $hostArguments += @('--sim-api-dir', $SimulatorApiDirectory) }
    if ($GitExecutable) { $hostArguments += @('--git-executable', $GitExecutable) }
    if ($UaClientIdentity) { $hostArguments += @('--ua-client-identity', $UaClientIdentity) }
    @{ mcpServers = @{ $ServerName = @{ command = $hostExecutable; args = $hostArguments } } } | ConvertTo-Json -Depth 6
    return
}
Assert-WindowsPath $BundlePath 'BundlePath'
$launcher = $BundlePath.TrimEnd('\','/') + '\scripts\Start-TiaMcp.ps1'
$launcherArguments = @('-TimeoutSeconds', $TimeoutSeconds.ToString())
foreach ($override in @(@{value=$ArtifactsDirectory; name='ArtifactsDirectory'}, @{value=$TiaApiDirectory; name='TiaApiDirectory'}, @{value=$SimulatorApiDirectory; name='SimulatorApiDirectory'}, @{value=$GitExecutable; name='GitExecutable'})) {
    if ($override.value) { $launcherArguments += @(('-' + $override.name), $override.value) }
}
if ($StrictBundle) { $launcherArguments += '-StrictBundle' }
if ($UaClientIdentity) { $launcherArguments += @('-UaClientIdentity', $UaClientIdentity) }
if ($Toolsets) { $launcherArguments += @('-Toolsets', $Toolsets) }
if ($EnableSafetyChanges) { $launcherArguments += '-EnableSafetyChanges' }
if ($SessionMode -eq 'InteractiveUser') { $launcherArguments += '-InteractiveSession' }
if ($SshHost) {
    if ($SshHost -notmatch '^(?:[a-zA-Z0-9_][a-zA-Z0-9_.-]*@)?[a-zA-Z0-9_][a-zA-Z0-9_.-]*$') {
        throw 'SshHost must be a host alias or user@hostname from your existing OpenSSH configuration.'
    }
    # OpenSSH's Windows default shell may be cmd or PowerShell. A UTF-16 encoded
    # command avoids a second shell parsing any caller-supplied path as syntax.
    $literal = "'" + $launcher.Replace("'", "''") + "'"
    $remoteScript = '& ' + $literal
    for ($index = 0; $index -lt $launcherArguments.Count; $index++) {
        $argument = $launcherArguments[$index]
        if ($argument.StartsWith('-')) { $remoteScript += ' ' + $argument }
        else { $remoteScript += " '" + $argument.Replace("'", "''") + "'" }
    }
    $remoteScript += '; exit $LASTEXITCODE'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($remoteScript))
    $remoteCommand = 'powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -EncodedCommand ' + $encoded
    $server = @{ command = 'ssh.exe'; args = @('-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes', '-o', ('ConnectTimeout=' + $ConnectTimeoutSeconds), '-o', 'ConnectionAttempts=1', '-o', 'ServerAliveInterval=15', '-o', 'ServerAliveCountMax=3', '--', $SshHost, $remoteCommand) }
} else {
    $server = @{ command = 'powershell.exe'; args = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'RemoteSigned', '-File', $launcher) + $launcherArguments }
}
@{ mcpServers = @{ $ServerName = $server } } | ConvertTo-Json -Depth 6
