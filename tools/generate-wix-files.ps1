param(
    [Parameter(Mandatory)]
    [string]$DistDir,

    [Parameter(Mandatory)]
    [string]$Output
)

$ErrorActionPreference = "Stop"
$dist = (Resolve-Path $DistDir).Path

function Escape-Xml([string]$Value) {
    return [System.Security.SecurityElement]::Escape($Value)
}

$directories = [ordered]@{}
$componentIds = [System.Collections.Generic.List[string]]::new()
$nextId = 0

function Get-DirectoryId([string]$RelativePath) {
    $script:nextId++
    return "dir{0:D4}" -f $script:nextId
}

function Convert-Directory([string]$DirectoryPath, [string]$RelativePath) {
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($directory in Get-ChildItem -LiteralPath $DirectoryPath -Directory | Sort-Object Name) {
        $childRelative = if ($RelativePath) { Join-Path $RelativePath $directory.Name } else { $directory.Name }
        $directoryId = Get-DirectoryId $childRelative
        $lines.Add("      <Directory Id=`"$directoryId`" Name=`"$(Escape-Xml $directory.Name)`">")
        foreach ($line in Convert-Directory $directory.FullName $childRelative) {
            $lines.Add($line)
        }
        $lines.Add("      </Directory>")
    }

    foreach ($file in Get-ChildItem -LiteralPath $DirectoryPath -File | Sort-Object Name) {
        $script:nextId++
        $componentId = "cmp{0:D4}" -f $script:nextId
        $fileId = "file{0:D4}" -f $script:nextId
        $componentIds.Add($componentId)
        $lines.Add("      <Component Id=`"$componentId`" Guid=`"*`">")
        $lines.Add("        <File Id=`"$fileId`" Source=`"$(Escape-Xml $file.FullName)`" KeyPath=`"yes`" />")
        $lines.Add("      </Component>")
    }

    return $lines
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('<?xml version="1.0" encoding="utf-8"?>')
$lines.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$lines.Add('  <Fragment>')
$lines.Add('    <DirectoryRef Id="INSTALLFOLDER">')

foreach ($directory in Get-ChildItem -LiteralPath $dist -Directory | Sort-Object Name) {
    $directoryId = Get-DirectoryId $directory.Name
    $lines.Add("      <Directory Id=`"$directoryId`" Name=`"$(Escape-Xml $directory.Name)`">")
    foreach ($line in Convert-Directory $directory.FullName $directory.Name) {
        $lines.Add($line)
    }
    $lines.Add("      </Directory>")
}

foreach ($file in Get-ChildItem -LiteralPath $dist -File | Sort-Object Name) {
    $script:nextId++
    $componentId = "cmp{0:D4}" -f $script:nextId
    $fileId = "file{0:D4}" -f $script:nextId
    $componentIds.Add($componentId)
    $lines.Add("      <Component Id=`"$componentId`" Guid=`"*`">")
    $lines.Add("        <File Id=`"$fileId`" Source=`"$(Escape-Xml $file.FullName)`" KeyPath=`"yes`" />")
    $lines.Add("      </Component>")
}

$lines.Add("    </DirectoryRef>")
$lines.Add('    <ComponentGroup Id="DistFiles">')
foreach ($componentId in $componentIds) {
    $lines.Add("      <ComponentRef Id=`"$componentId`" />")
}
$lines.Add("    </ComponentGroup>")
$lines.Add("  </Fragment>")
$lines.Add("</Wix>")

$encoding = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines((Resolve-Path -LiteralPath (Split-Path -Parent $Output) -ErrorAction Stop).Path + "\" + (Split-Path -Leaf $Output), $lines, $encoding)
