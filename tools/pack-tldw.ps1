#Requires -Version 7.2
<#
.SYNOPSIS
Create the tldw tool from an unsigned Shofli pack or a Release workflow's packages artifact.
.EXAMPLE
./tools/pack-tldw.ps1 -Version 0.4.1 -Source artifacts/packages -All
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,
    [string] $Source,
    [string] $Output,
    [switch] $All,
    [string] $ExpectedCommit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Source) { $Source = Join-Path $root 'artifacts/packages' }
if (-not $Output) { $Output = Join-Path $root 'artifacts/tldw' }
$Source = (Resolve-Path -LiteralPath $Source).Path
$Output = (New-Item -ItemType Directory -Force -Path $Output).FullName
$project = Join-Path $root 'src/Shofli/Shofli.csproj'
$supported = (Select-Xml -Path $project -XPath '/Project/PropertyGroup/RuntimeIdentifiers').Node.InnerText.Split(';')
$title = "TL;DW — Too Long; Didn't Watch"

# Only edit package metadata. In particular do not rebuild, extract or recompress the
# executable, the Copilot runtime or its platform-specific files and permission bits.
function Read-Part($Zip, [string] $Name) {
    $part = $Zip.GetEntry($Name)
    if (-not $part) { throw "Missing $Name in the Shofli package." }
    $doc = [xml]::new()
    $stream = $part.Open()
    try { $doc.Load($stream) } finally { $stream.Dispose() }
    return $doc
}

function Write-Part($Zip, [string] $Name, [xml] $Document) {
    $existing = $Zip.GetEntry($Name)
    if ($existing) { $existing.Delete() }
    $stream = $Zip.CreateEntry($Name).Open()
    try { $Document.Save($stream) } finally { $stream.Dispose() }
}

function New-AliasPackage([string] $Rid) {
    $suffix = if ($Rid) { ".$Rid" } else { '' }
    $old = "Shofli$suffix"
    $id = "tldw$suffix"
    $inputFile = Join-Path $Source "$old.$Version.nupkg"
    $outputFile = Join-Path $Output "$id.$Version.nupkg"
    $temp = "$outputFile.tmp"
    Copy-Item -LiteralPath $inputFile -Destination $temp -Force
    try {
        $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Update)
        try {
            if ($zip.GetEntry('.signature.p7s')) { throw 'Use the unsigned Release artifact, not a signed package from NuGet.org.' }
            $spec = Read-Part $zip "$old.nuspec"
            $meta = $spec.package.metadata
            if ($meta.id -cne $old -or $meta.version -cne $Version) { throw "Unexpected identity in $inputFile." }
            if ($ExpectedCommit -and $meta.repository.commit -cne $ExpectedCommit) { throw "Wrong commit in $inputFile." }
            $meta.id = $id
            $meta.description = "$title. The official tldw command for Shofli. $($meta.description)"
            $meta.tags = "tldw shofli $($meta.tags)"
            $titleNode = $spec.CreateElement('title', $meta.NamespaceURI)
            $titleNode.InnerText = $title
            [void]$meta.AppendChild($titleNode)
            $zip.GetEntry("$old.nuspec").Delete()
            Write-Part $zip "$id.nuspec" $spec

            $rels = Read-Part $zip '_rels/.rels'
            $manifest = $rels.Relationships.Relationship | Where-Object Target -CEQ "/$old.nuspec"
            $manifest.SetAttribute('Target', "/$id.nuspec")
            Write-Part $zip '_rels/.rels' $rels

            $corePath = 'package/services/metadata/core-properties/nuget.psmdcp'
            $core = Read-Part $zip $corePath
            $core.GetElementsByTagName('dc:identifier')[0].InnerText = $id
            $core.GetElementsByTagName('dc:description')[0].InnerText = $meta.description
            $core.GetElementsByTagName('keywords')[0].InnerText = $meta.tags
            Write-Part $zip $corePath $core

            # Both the pointer and the RID-specific manifest must name tldw. The RID
            # manifest determines the installed shim name; its EntryPoint stays shofli.
            $settingsPath = ($zip.Entries | Where-Object FullName -Like 'tools/*/DotnetToolSettings.xml').FullName
            $settings = Read-Part $zip $settingsPath
            $command = $settings.DotNetCliTool.Commands.Command
            if ($command.GetAttribute('Name') -cne 'shofli') { throw "Unexpected command in $inputFile." }
            $command.SetAttribute('Name', 'tldw')
            if (-not $Rid) {
                foreach ($platform in $settings.DotNetCliTool.RuntimeIdentifierPackages.RuntimeIdentifierPackage) {
                    $runtime = $platform.RuntimeIdentifier
                    if ($runtime -cnotin $supported -or $platform.Id -cne "Shofli.$runtime") { throw "Unexpected platform: $runtime" }
                    $platform.SetAttribute('Id', "tldw.$runtime")
                    $runtime
                }
            }
            Write-Part $zip $settingsPath $settings
        } finally { $zip.Dispose() }
        Move-Item -LiteralPath $temp -Destination $outputFile -Force
        Write-Host "Packed $id $Version"
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
}

$rids = @(New-AliasPackage '')
if (!$rids.Count -or ($All -and (Compare-Object $supported $rids -CaseSensitive))) {
    throw 'The Shofli pointer does not list the expected platforms.'
}
foreach ($rid in $rids) { New-AliasPackage $rid }
Write-Host "Try it:  dotnet dnx --source `"$Output`" tldw@$Version --yes"
