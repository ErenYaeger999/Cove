#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateRange(5,1800)] [int] $IdleSeconds = 60,
    [ValidateRange(5,1800)] [int] $SweepSeconds = 20,
    [ValidateRange(5,1800)] [int] $PopupSeconds = 12,
    [ValidateSet('idle','sweep','popup','live')] [string[]] $Modes = @('live','sweep','popup')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root '.local/rust-app/Cove.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Build the app first with .\build.ps1 -Test -Publish.' }
& "$root/build.ps1" -Tools | Out-Host
$folder = Join-Path $root ('.local/bench-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$null = New-Item -ItemType Directory -Path $folder
Write-Host "Cove raw measurements in $folder"
foreach ($mode in $Modes) {
    $duration = switch ($mode) { 'idle' { $IdleSeconds } 'live' { $IdleSeconds } 'sweep' { $SweepSeconds } 'popup' { $PopupSeconds } }
    $report = Join-Path $folder "$mode.frames.json"
    $stats = Join-Path $folder "$mode.resources.json"
    $arguments = "--probe $mode $($duration + 13) $mode.frames.json"
    $app = Start-Process -FilePath $exe -WorkingDirectory $folder -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        $result = & "$PSScriptRoot/Measure-Preview.ps1" -ProcessId $app.Id -WarmupSeconds 5 -Seconds $duration -OutputFile $stats |
            ConvertFrom-Json
        if (-not $app.WaitForExit(20000) -or $app.ExitCode -ne 0) { throw "Probe failed in $mode." }
        $frames = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if ($frames.Fallback -or $frames.Frames -lt (1 + $frames.Ticks) -or
            ($mode -eq 'idle' -and $frames.Ticks -ne 0) -or
            ($mode -eq 'live' -and ($frames.Ticks -ne 0 -or $frames.ShellUpdates -lt 1)) -or
            ($mode -eq 'sweep' -and $frames.Ticks -lt $duration) -or
            ($mode -eq 'popup' -and ($frames.OpenCount -lt 2 -or $frames.Intervals -lt $duration))) {
            throw "Unexpected frame counts or unavailable wallpaper. Review $report."
        }
        [pscustomobject]@{
            Mode = $mode
            Samples = $result.Samples
            PrivateWorkingSetMiB = $result.PrivateWorkingSetMiB.Average
            PrivateCommitMiB = $result.PrivateCommitMiB.Average
            CpuMachinePercent = $result.CpuMachinePercent.Average
            CpuOneCorePercent = $result.CpuOneCorePercent.Average
            GPUValidSamples = $result.GpuValidSamples
            Ticks = $frames.Ticks
            Paints = $frames.Frames
            IntervalP95Ms = $frames.FrameIntervalP95Ms
            OpenCount = $frames.OpenCount
            OpenP95Ms = $frames.OpenP95Ms
            DrawP95Ms = $frames.DrawP95Ms
        }
    } finally { $app.Dispose() }
}
