[CmdletBinding()]
param([string]$Images, [string]$LeftRoot, [string]$RightRoot, [string]$OriginalRight,
      [string]$ExcelLeft, [string]$ExcelRight)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$exe=Join-Path ([IO.Path]::GetTempPath()) ("TwinDiff-Gui-"+[Guid]::NewGuid().ToString("N")+".exe")
$src=@(Get-ChildItem -LiteralPath $root -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
foreach($name in @('GuiTests.cs','XlsTests.cs','WordTests.cs','XlsxTests.cs')) { $src+=Join-Path $PSScriptRoot $name }
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:TwinDiff.GuiTests /platform:x64 /langversion:5 /codepage:65001 /warn:4 /warnaserror+ /reference:System.IO.Compression.dll,System.Xml.dll,System.Xml.Linq.dll "/win32manifest:$root\app.manifest" "/win32icon:$root\TwinDiff.ico" "/out:$exe" @src
    if($LASTEXITCODE -ne 0){throw 'GUI test compilation failed'}
    if ($Images -and $ExcelLeft -and $ExcelRight) { & $exe $Images '--excel' $ExcelLeft $ExcelRight }
    elseif ($Images -and $LeftRoot -and $RightRoot -and $OriginalRight) { & $exe $Images $LeftRoot $RightRoot $OriginalRight }
    elseif ($Images -and $LeftRoot -and $RightRoot) { & $exe $Images $LeftRoot $RightRoot }
    elseif ($Images) { & $exe $Images }
    else { & $exe }
    if($LASTEXITCODE -ne 0){throw 'GUI tests failed'}
} finally {
    if(Test-Path -LiteralPath $exe){Remove-Item -LiteralPath $exe}
}
