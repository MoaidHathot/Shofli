#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'snapshot-contract.ps1')

$commit = '97617af01030fdb431b4a28e5f1a849bc9a19a9c'
if (!(Test-LegacyBackfill tldw 0.4.1 $commit) -or
    (Test-LegacyBackfill tldw 0.4.1 '') -or
    (Test-LegacyBackfill tldw 0.4.1 ('f' * 40)) -or
    (Test-LegacyBackfill tldw 0.4.2 $commit)) { throw 'Wrong backfill contract' }

function Expect-Rejected([byte[]] $Bytes, [bool] $Legacy) {
    try { Assert-MonochromeSnapshot $Bytes $Legacy }
    catch { return }
    throw "Accepted invalid output (legacy=$Legacy)"
}

$utf8 = [Text.Encoding]::UTF8
$plain = ('180°C'.PadRight(132) + "`n") * 42
$old = "`e[22m`e[1m" + $plain.Replace("`n", "`e[0m`r`n")
Assert-MonochromeSnapshot $utf8.GetBytes($plain) $false
Assert-MonochromeSnapshot $utf8.GetBytes($old) $true
Expect-Rejected $utf8.GetBytes($old) $false
Expect-Rejected $utf8.GetBytes($plain.Replace("`n", "`r`n")) $false
Expect-Rejected $utf8.GetBytes("`e[1m$plain") $false
foreach ($invalid in @("`e[2J", "`e[38;2;0;1;2m", "`e]8;;abc`a", "`ePq`e\", "`r", "`u{feff}")) {
    Expect-Rejected $utf8.GetBytes($invalid + $plain) $true
}
Expect-Rejected $utf8.GetBytes($plain.Replace('180°C', '180?C')) $true
Expect-Rejected $utf8.GetBytes($plain.Substring(1)) $true
Expect-Rejected $utf8.GetBytes($plain.Substring(133)) $true
Expect-Rejected ([byte[]](0xff) + $utf8.GetBytes($plain)) $true
Write-Host 'PASS current and historical monochrome snapshot contracts'
