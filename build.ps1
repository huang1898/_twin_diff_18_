[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$icon = Join-Path $PSScriptRoot 'TwinDiff.ico'
foreach ($inputFile in @($compiler, $manifest, $icon)) {
    if (-not (Test-Path -LiteralPath $inputFile -PathType Leaf)) {
        throw "Required build file not found: $inputFile"
    }
}

$bin = Join-Path $PSScriptRoot 'bin'
[void][System.IO.Directory]::CreateDirectory($bin)
$output = Join-Path $bin 'TwinDiff.exe'
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' |
    Sort-Object Name | Select-Object -ExpandProperty FullName)
$flags = @(
    '/nologo', '/noconfig', '/target:winexe', '/main:TwinDiff.Program', '/platform:x64',
    '/langversion:5', '/codepage:65001', '/warn:4', '/warnaserror+', '/optimize+',
    '/reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.IO.Compression.dll,System.Xml.dll,System.Xml.Linq.dll',
    "/win32manifest:$manifest", "/win32icon:$icon", "/out:$output"
)
& $compiler @flags @sources
if ($LASTEXITCODE -ne 0) { throw "TwinDiff compilation failed (exit $LASTEXITCODE)." }
Write-Output "Built $output"
