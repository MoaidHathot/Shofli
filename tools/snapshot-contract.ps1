# Only the successful pre-Masrah tag builds may use the historical wire format.
# A CI version, a new tag or a future backfill must still pass the strict check.
function Test-LegacyBackfill([string] $Package, [string] $Version, [string] $BackfillCommit) {
    if (!$BackfillCommit) { return $false }
    if ($Package -ne 'tldw') { throw 'Only tldw can be backfilled.' }
    $legacy = @{
        '0.1.0' = '27872a88ced427217f719f1041a5f4b36df584a8'
        '0.1.1' = '3243ab8e53a7bc03d2d62561fecfdf56216389b6'
        '0.4.0' = '5b132fd93901ca7b61cef3f948b5eff0f43cb0c1'
        '0.4.1' = '97617af01030fdb431b4a28e5f1a849bc9a19a9c'
    }
    return $legacy[$Version] -ceq $BackfillCommit
}

function Assert-MonochromeSnapshot([byte[]] $Bytes, [bool] $Legacy) {
    $text = [Text.UTF8Encoding]::new($false, $true).GetString($Bytes)
    if ($Legacy) {
        # Old AnsiWriter used CRLF and reset/bold/dim/italic/underline, even
        # without color. Don't strip arbitrary CSI, colors, hyperlinks or images.
        $text = ($text -creplace '\x1b\[(?:0|[1-4]|2[234])m', '').Replace("`r`n", "`n")
    }
    if ($text -cmatch '[\x00-\x09\x0b-\x1f\x7f-\x9f\ufeff]' -or !$text.EndsWith("`n") -or !$text.Contains('180°C')) {
        throw 'Invalid monochrome snapshot: expected UTF-8 content, LF rows and no terminal controls.'
    }
    # In this specific --ascii demo fixture all characters, including °, are one cell.
    $rows = $text.Split("`n")
    if ($rows.Count -ne 43 -or ($rows[0..41] | Where-Object { $_.Length -ne 132 }).Count) {
        throw 'Invalid monochrome snapshot: expected 42 rows of 132 columns.'
    }
}
