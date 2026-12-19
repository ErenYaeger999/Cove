#requires -Version 7.0
# Samples one process with the external, read-only Rust sampler.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateRange(1,2147483647)] [int] $ProcessId,
    [ValidateRange(1,86400)] [int] $Seconds = 60,
    [ValidateRange(0,86400)] [int] $WarmupSeconds = 5,
    [ValidateNotNullOrEmpty()] [string] $OutputFile
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$target = [Diagnostics.Process]::GetProcessById($ProcessId)
try { $created = $target.StartTime.ToFileTimeUtc() } finally { $target.Dispose() }
$sampler = Join-Path $root 'target/release/examples/resources.exe'
if (!(Test-Path -LiteralPath $sampler)) { & "$root/build.ps1" -Tools | Out-Host }
$output = & $sampler $ProcessId $created $WarmupSeconds $Seconds
if ($LASTEXITCODE) { throw 'Resource sampling failed.' }
$json = $output -join [Environment]::NewLine
if ($OutputFile) { Set-Content -LiteralPath $OutputFile -Value $json -Encoding utf8NoBOM }
$json
