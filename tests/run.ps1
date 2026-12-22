[CmdletBinding()]
param(
    [string]$SampleLeft,
    [string]$SampleRight
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw "The .NET Framework x64 C# compiler was not found: $compiler"
}
$samples = @()
if ($SampleLeft -or $SampleRight) {
    foreach ($path in @($SampleLeft, $SampleRight)) {
        if (-not $path -or -not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw 'Supply both -SampleLeft and -SampleRight as existing file paths.'
        }
        $samples += (Get-Item -LiteralPath $path).FullName
    }
}

$root = Split-Path -Parent $PSScriptRoot
$suites = [ordered]@{
    DiffTests   = @('Diff.cs')
    LineChangesTests = @('Diff.cs','LineChanges.cs')
    ThreeWayTests = @('Diff.cs', 'ThreeWay.cs')
    FileTests   = @('FileStore.cs')
    FolderTests = @('FolderScan.cs')
    CopyTests   = @('CopyDialog.cs', 'FileStore.cs', 'FolderScan.cs')
    HexTests    = @('Hex.cs', 'FileStore.cs')
    CompoundTests = @('Compound.cs')
    XlsTests = @('Compound.cs','Sheet.cs','XlsReader.cs')
    XlsxTests = @('Sheet.cs','XlsxReader.cs')
    WordTests = @('Compound.cs','WordReader.cs')
    SheetDiffTests = @('Sheet.cs','SheetDiff.cs','Diff.cs')
    SheetPictureTests = @('SheetPictures.cs')
}
$flags = @(
    '/nologo', '/noconfig', '/target:exe', '/platform:x64', '/langversion:5',
    '/codepage:65001', '/warn:4', '/warnaserror+', '/optimize+',
    '/reference:System.dll,System.Core.dll,System.Xml.dll,System.Xml.Linq.dll,System.IO.Compression.dll,System.Drawing.dll'
)
foreach ($name in $suites.Keys) {
    $sources = @(Join-Path $PSScriptRoot "$name.cs")
    foreach ($file in $suites[$name]) { $sources += Join-Path $root $file }
    $options = $flags
    if ($name -eq 'CopyTests') {
        $options += '/reference:System.Windows.Forms.dll'
    }
    $exe = Join-Path ([System.IO.Path]::GetTempPath()) "TwinDiff-$name-$([guid]::NewGuid().ToString('N')).exe"
    try {
        Write-Output "Running $name"
        & $compiler @options "/out:$exe" @sources
        if ($LASTEXITCODE -ne 0) { throw "$name compilation failed (exit $LASTEXITCODE)." }
        if ($name -eq 'DiffTests') { & $exe @samples }
        else { & $exe }
        if ($LASTEXITCODE -ne 0) { throw "$name failed (exit $LASTEXITCODE)." }
    }
    finally {
        if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
    }
}
Write-Output "All $($suites.Count) test suites passed."
