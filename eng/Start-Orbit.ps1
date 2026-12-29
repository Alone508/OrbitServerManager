param(
    [string]$DevRoot,
    [switch]$BuildOnly,
    [switch]$SoftwareRendering,
    [switch]$Rebuild,
    [switch]$PlatformRendering
)

# Use an isolated SDK when supplied, otherwise rely on the current .NET 10 environment.
$ErrorActionPreference = 'Stop'
if ($DevRoot) {
    if (!(Test-Path -LiteralPath "$DevRoot\dotnet\dotnet.exe")) { throw 'SDK not found under DevRoot' }
    $env:DOTNET_ROOT = "$DevRoot\dotnet"
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
    $env:DOTNET_CLI_HOME = "$DevRoot\home"
    $env:NUGET_PACKAGES = "$DevRoot\packages"
    $env:NUGET_HTTP_CACHE_PATH = "$DevRoot\http"
}

Push-Location (Join-Path $PSScriptRoot '..')
try {
    $output = Join-Path (Get-Location) 'artifacts\local-v023'
    if ($Rebuild -or $BuildOnly -or !(Test-Path "$output\Orbit.exe") -or !(Test-Path "$output\Agent\Orbit.Agent.exe")) {
        dotnet publish src/Orbit.Desktop/Orbit.Desktop.csproj -c Release -o $output
        if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }
        dotnet publish src/Orbit.Agent/Orbit.Agent.csproj -c Release -o "$output\Agent"
        if ($LASTEXITCODE -ne 0) { throw 'Agent publish failed' }
    }
    if (!$BuildOnly) {
        if ($PlatformRendering) { & "$output\Orbit.exe" --platform-rendering }
        elseif ($SoftwareRendering) { & "$output\Orbit.exe" --software-rendering }
        else { & "$output\Orbit.exe" }
    }
} finally {
    Pop-Location
}
