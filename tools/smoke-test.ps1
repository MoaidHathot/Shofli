#Requires -Version 7.2
<#
.SYNOPSIS
Runs packed Shofli packages through `dotnet dnx`, the way users get them.

.DESCRIPTION
Checks that the tool installs and runs, draws its screens, completes a scripted watch (no network,
no tokens), and that the Copilot runtime bundled for this platform starts. A Copilot sign-in isn't
required, so this works on CI runners too.

.EXAMPLE
./tools/smoke-test.ps1 -Version 0.1.0-local.20261215120000
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,
    [string] $Source
)

$ErrorActionPreference = 'Stop'
if (-not $Source) { $Source = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/packages' }
$Source = (Resolve-Path $Source).Path
$env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
$env:DOTNET_NOLOGO = '1'

# Returns stdout and stderr separately, with escape sequences stripped from both.
function Invoke-Shofli([string[]] $Arguments) {
    $lines = & dotnet dnx --source $Source "Shofli@$Version" --yes -- @Arguments 2>&1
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

Assert-Shofli 'dnx installs and runs the tool' @('--version') "Shofli $Version"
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
