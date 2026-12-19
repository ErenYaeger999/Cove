#requires -Version 7.0
# Uses the release renderer with synthetic data and no visible windows.
[CmdletBinding()]
param([string] $Executable = "$PSScriptRoot/../.local/rust-app/Cove.exe")
$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath $Executable
$report = Join-Path ([IO.Path]::GetTempPath()) ("Cove-media-" + [Guid]::NewGuid() + '.json')
try {
    $argsForCove = '--measure media "' + $report + '"'
    $p = Start-Process -FilePath $exe.FullName -ArgumentList $argsForCove -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode) { throw 'Cove media measurement failed.' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    $result | Add-Member -NotePropertyName BinarySHA256 -NotePropertyValue (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
    $result | ConvertTo-Json -Depth 8
} finally {
    if (Test-Path -LiteralPath $report -PathType Leaf) { Remove-Item -LiteralPath $report }
}
