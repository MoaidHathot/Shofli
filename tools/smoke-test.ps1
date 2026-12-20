#Requires -Version 7.2
<#
.SYNOPSIS
Runs packed Shofli packages through `dotnet dnx`, the way users get them.

.DESCRIPTION
Checks that the tool installs and runs, draws its screens, completes a scripted watch (no network,
no tokens), and that the Copilot runtime bundled for this platform starts. A Copilot sign-in isn't
required, so this works on CI runners too.
With -Full, also inspect every platform listed in the package and test Markdown and JSON reports
from both the installed command and dnx.

.EXAMPLE
./tools/smoke-test.ps1 -Version 0.1.0-local.20261215120000
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,
    [string] $Source,
    [ValidateSet('Shofli', 'tldw')]
    [string] $Package = 'Shofli',
    [switch] $Full,
    [ValidatePattern('^[0-9a-f]{40}$')]
    [string] $BackfillCommit
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'snapshot-contract.ps1')
$legacy = Test-LegacyBackfill $Package $Version $BackfillCommit
if (-not $Source) { $Source = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/packages' }
$Source = (Resolve-Path $Source).Path
$env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
$env:DOTNET_NOLOGO = '1'

# Returns stdout and stderr separately, with escape sequences stripped from both.
function Invoke-Shofli([string[]] $Arguments) {
    $lines = & dotnet dnx --source $Source "$Package@$Version" --yes -- @Arguments 2>&1
    $exitCode = $LASTEXITCODE
    $output = [Text.StringBuilder]::new()
    $errors = [Text.StringBuilder]::new()
    foreach ($line in $lines) {
        $target = if ($line -is [Management.Automation.ErrorRecord]) { $errors } else { $output }
        $text = "$line" -replace "`e\[[0-9;?]*[ -/]*[@-~]", ''
        [void]$target.AppendLine($text)
    }
    [pscustomobject]@{ ExitCode = $exitCode; Output = $output.ToString(); Error = $errors.ToString() }
}

function Assert-Shofli([string] $What, [string[]] $Arguments, [string] $Expect) {
    $result = Invoke-Shofli $Arguments
    if ($result.ExitCode -ne 0 -or -not $result.Output.Contains($Expect, [StringComparison]::Ordinal)) {
        Write-Host $result.Output
        Write-Host $result.Error
        throw "FAIL $What (exit code $($result.ExitCode); expected to see '$Expect')."
    }
    Write-Host "PASS $What"
}

function Assert-SnapshotBytes([string] $Exe, [string[]] $Prefix) {
    # PowerShell's normal pipeline strips line endings. Use the raw output
    # stream here, before the ANSI-tolerant checks for other CLI modes.
    $start = [Diagnostics.ProcessStartInfo]::new($Exe)
    if ($IsWindows -and [IO.Path]::GetExtension($Exe) -eq '.cmd') {
        # .NET 11 creates a command script for RID-specific tool packages.
        $start.FileName = $env:ComSpec
        $start.WorkingDirectory = Split-Path $Exe
        $start.ArgumentList.Add('/d')
        $start.ArgumentList.Add('/c')
        $start.ArgumentList.Add([IO.Path]::GetFileName($Exe))
    }
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in @($Prefix) + @('--snapshot', 'watching', '--width', '132', '--height', '42', '--time', '9', '--color', 'none', '--ascii', '--image', 'sixel')) {
        $start.ArgumentList.Add($arg)
    }
    $proc = [Diagnostics.Process]::Start($start)
    $bytes = [IO.MemoryStream]::new()
    try {
        $errors = $proc.StandardError.ReadToEndAsync()
        $proc.StandardOutput.BaseStream.CopyTo($bytes)
        $proc.WaitForExit()
        if ($proc.ExitCode) { throw $errors.GetAwaiter().GetResult() }
        Assert-MonochromeSnapshot $bytes.ToArray() $legacy
        Write-Host "PASS $Exe raw monochrome output (legacy backfill: $legacy)"
    } finally { $proc.Dispose(); $bytes.Dispose() }
}

function Read-Entry($Archive, [string] $Path) {
    $reader = [IO.StreamReader]::new($Archive.GetEntry($Path).Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Assert-BackfillSource($Archive, [string] $Id) {
    if (!$BackfillCommit) { return }
    $meta = ([xml](Read-Entry $Archive "$Id.nuspec")).package.metadata
    if ($meta.id -cne $Id -or $meta.version -cne $Version -or $meta.repository.commit -cne $BackfillCommit) {
        throw "Backfill identity or commit mismatch: $Id"
    }
}

function Assert-RuntimeBundles {
    $pointer = [IO.Compression.ZipFile]::OpenRead((Join-Path $Source "$Package.$Version.nupkg"))
    try {
        Assert-BackfillSource $pointer $Package
        $settings = ($pointer.Entries | Where-Object FullName -Like 'tools/*/DotnetToolSettings.xml').FullName
        $manifest = ([xml](Read-Entry $pointer $settings)).DotNetCliTool
    } finally { $pointer.Dispose() }
    $platforms = $manifest.RuntimeIdentifierPackages.RuntimeIdentifierPackage
    if (!$platforms -or $manifest.Commands.Command.Name -cne $command) { throw "Invalid $Package pointer" }
    foreach ($platform in $platforms) {
        $rid = $platform.RuntimeIdentifier
        if ($platform.Id -cne "$Package.$rid") { throw "Wrong $rid target in $Package" }
        $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Source "$Package.$rid.$Version.nupkg"))
        try {
            Assert-BackfillSource $archive "$Package.$rid"
            $settings = ($archive.Entries | Where-Object FullName -Like 'tools/*/DotnetToolSettings.xml').FullName
            $target = ([xml](Read-Entry $archive $settings)).DotNetCliTool.Commands.Command
            $root = $settings.Substring(0, $settings.LastIndexOf('/'))
            if ($target.Name -cne $command -or $target.EntryPoint -notin 'shofli','shofli.exe') { throw "Wrong command in $rid" }
            $deps = (Read-Entry $archive "$root/shofli.deps.json" | ConvertFrom-Json -AsHashtable).libraries
            $files = @('shofli.dll','StbImageSharp.dll','StbImageWriteSharp.dll','Microsoft.Copilot.SDK.dll',"runtimes/$rid/native/runtime.node")
            $renderer = 'legacy renderer'
            if ($legacy) {
                if ($deps.Keys -match '^Masrah[./]' -or $archive.GetEntry("$root/Masrah.dll")) { throw "Unexpected Masrah dependency in legacy $rid" }
            } else {
                $versions = foreach ($id in 'Masrah','Masrah.Globalization','Masrah.Imaging.Stb') {
                    $key = $deps.Keys | Where-Object { $_ -like "$id/*" }
                    if (!$key -or $deps[$key].type -ne 'package') { throw "Missing $id package in $rid" }
                    $files += "$id.dll"
                    $key.Split('/')[1]
                }
                if (@($versions | Sort-Object -Unique).Count -ne 1) { throw "Mixed Masrah versions on $rid" }
                $renderer = "Masrah $($versions[0])"
            }
            foreach ($file in $files) {
                if (!$archive.GetEntry("$root/$file").Length) { throw "Missing $file on $rid" }
            }
            if ($archive.Entries.FullName -match '/(xunit|Masrah\.Testing|Shofli\.Tests)') { throw "Test files on $rid" }
            Write-Host "PASS $command $rid runtime and $renderer"
        } finally { $archive.Dispose() }
    }
}

$command = $Package.ToLowerInvariant()
if ($Full -or $BackfillCommit) { Assert-RuntimeBundles }
Assert-Shofli "dnx installs and runs $Package" @('--version') "Shofli $Version"
Assert-SnapshotBytes (Get-Command dotnet).Source @('dnx', '--source', $Source, "$Package@$Version", '--yes', '--')
$bin = [IO.Directory]::CreateTempSubdirectory('shofli-tools-').FullName
try {
    dotnet tool install "$Package@$Version" --tool-path $bin --source $Source
    if ($LASTEXITCODE -ne 0) { throw "FAIL installing $Package" }
    $exe = (Get-Command (Join-Path $bin $command) -CommandType Application | Select-Object -First 1).Source
    $actual = & $exe --version
    if ($LASTEXITCODE -ne 0 -or $actual -ne "Shofli $Version") { throw "FAIL running the installed $command command" }
    Write-Host "PASS $command runs Shofli under its own command name"
    Assert-SnapshotBytes $exe @()
    if ($Full) {
        $demo = @('--demo')
        if (!$legacy) { $demo += '--no-history' }
        $report = & $exe @demo --plain 2> (Join-Path $bin 'plain.log')
        if ($LASTEXITCODE -or ($report -join "`n") -notmatch '## Key moments') { throw "FAIL $command --plain" }
        $json = & $exe @demo --json 2> (Join-Path $bin 'json.log')
        if ($LASTEXITCODE -or !(($json -join "`n" | ConvertFrom-Json).moments.Count)) { throw "FAIL $command --json" }
        $dnx = Invoke-Shofli ($demo + '--json')
        if ($dnx.ExitCode -or !(($dnx.Output | ConvertFrom-Json).moments.Count)) { throw "FAIL dnx $Package --json" }
        Write-Host "PASS $command installed Markdown and JSON, dnx JSON"
    }
} finally {
    Remove-Item -LiteralPath $bin -Recurse -Force
}
Assert-Shofli 'the verdict screen renders' @('--snapshot', 'results', '--width', '120', '--height', '40', '--color', 'none') 'KEY MOMENTS'
Assert-Shofli 'a scripted watch runs end to end' @('--demo', '--plain') '## Key moments'

$doctor = Invoke-Shofli @('--doctor', '--json')
$start = $doctor.Output.IndexOf('{')
if ($start -lt 0) {
    Write-Host $doctor.Error
    throw 'FAIL shofli --doctor --json printed no report.'
}
$report = $doctor.Output.Substring($start) | ConvertFrom-Json
$report.checks | Format-Table id, status, detail -AutoSize | Out-String -Width 160 | Write-Host
$runtime = $report.checks | Where-Object id -EQ 'copilot-runtime'
if ($runtime.status -ne 'ok') { throw "FAIL the bundled Copilot runtime didn't start here: $($runtime.detail)" }
Write-Host 'PASS the bundled Copilot runtime starts on this platform'
# The doctor itself exits 1 where Copilot isn't signed in (CI); that's expected, so it mustn't leak out.
exit 0
