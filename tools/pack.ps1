#Requires -Version 7.2
<#
.SYNOPSIS
Packs Shofli as a dotnet tool: one small tool package plus one package per platform.

.DESCRIPTION
Each platform package carries that platform's Copilot runtime, so `dnx Shofli` downloads only
the one it needs. By default only this machine's platform is packed (one runtime download
instead of six); -RuntimeIdentifier picks others, and -All packs every platform.

.EXAMPLE
./tools/pack.ps1
Packs this machine's platform with a unique local version, then prints the dnx command to try it.

.EXAMPLE
./tools/pack.ps1 -RuntimeIdentifier linux-x64,osx-arm64
Packs two platforms, plus a tool package that points at just those two.

.EXAMPLE
./tools/pack.ps1 -Version 0.2.0 -All
Packs every platform, as the release workflow does.
#>
param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,
    [string[]] $RuntimeIdentifier,
    [switch] $All,
    [string] $Output
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/Shofli/Shofli.csproj'
if (-not $Output) { $Output = Join-Path $root 'artifacts/packages' }

function Get-ProjectProperty([string] $Name) {
    $node = Select-Xml -Path $project -XPath "/Project/PropertyGroup/$Name" | Select-Object -First 1
    if (-not $node) { throw "$Name is missing from $project." }
    $node.Node.InnerText.Trim()
}

# dnx caches packages by version, so every local pack gets a version of its own.
if (-not $Version) { $Version = "$(Get-ProjectProperty VersionPrefix)-local.$(Get-Date -Format yyyyMMddHHmmss)" }

$supported = (Get-ProjectProperty RuntimeIdentifiers).Split(';', [StringSplitOptions]::RemoveEmptyEntries)
$rids = if ($All) { $supported }
    elseif ($RuntimeIdentifier) { @($RuntimeIdentifier -split '[,;\s]+' | Where-Object { $_ }) }
    else {
        $os = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
        "$os-$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())"
    }
foreach ($rid in $rids) {
    if ($rid -notin $supported) { throw "Shofli doesn't pack for '$rid'. Supported: $($supported -join ', ')." }
}

New-Item -ItemType Directory -Force $Output | Out-Null
$arguments = @('pack', $project, '--configuration', 'Release', '--output', $Output, "-p:Version=$Version")
# -All packs the project's own list. A narrower list is quoted: MSBuild splits an unquoted ';' into
# separate properties, and keeps an escaped %3B as one literal RID.
if (-not $All) { $arguments += "-p:RuntimeIdentifiers=`"$($rids -join ';')`"" }
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'dotnet pack failed.' }

$expected = @("Shofli.$Version.nupkg") + @($rids | ForEach-Object { "Shofli.$_.$Version.nupkg" })
$missing = @($expected | Where-Object { -not (Test-Path (Join-Path $Output $_)) })
if ($missing) { throw "dotnet pack didn't produce: $($missing -join ', ')" }

Write-Host ''
foreach ($name in $expected) {
    $file = Get-Item (Join-Path $Output $name)
    Write-Host ('{0,8:N1} MB  {1}' -f ($file.Length / 1MB), $file.Name)
}
Write-Host ''
Write-Host "Try it:  dotnet dnx --source `"$Output`" Shofli@$Version --yes"
