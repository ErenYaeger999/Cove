#requires -Version 7.6
<#
.SYNOPSIS
Measures a clear quick-settings panel and Dock bake against the current wallpaper.
.EXAMPLE
pwsh -NoProfile -STA -File .\tools\Measure-Glass.ps1 -AssemblyPath .\.local\app\Cove.dll > .\.local\glass.json
.NOTES
Run each build in a fresh process on the same machine and wallpaper. Use the published
folder with its desktop runtime. No window, screenshot, wallpaper path or image output.
Elapsed times cover the two reflective Bake calls, excluding wallpaper loading and
bitmap disposal. P95 uses nearest rank, the maximum of 12 samples. Process CPU uses
TotalProcessorTime over all 12 rounds, including disposal, runtime workers and the
PowerShell loop. This clock can be coarse or undercount time on some hosts. Compare
Pair.MedianMs and Pair.P95Ms for elapsed cost. CPU per pair is an arithmetic mean.
Controls measures Scene.Act(Network) separately with and without the cached
background. Includes text, icons and row lenses, excludes OS status and presentation.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $AssemblyPath)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -ne 10 -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run in Windows x64 PowerShell 7.6 on .NET 10 with -STA.'
}

$file = Get-Item -LiteralPath $AssemblyPath
$assembly = [Reflection.Assembly]::LoadFrom($file.FullName)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$wallpaper = $assembly.GetType('Cove.Wallpaper', $true)
$load = $wallpaper.GetMethod('Load', $flags)
$bake = $assembly.GetType('Cove.Glass', $true).GetMethod('Bake', $flags)
$panelHeight = if ($assembly.GetType('Cove.Quick')) { 444 } else { 374 }
$clear = [Enum]::ToObject($assembly.GetType('Cove.Finish', $true), 0)
$source = $wallpaper.GetMethod('SystemPath', $flags).Invoke($null, $null)
if (!$source) { throw 'No readable Windows wallpaper was found.' }

$rounds = 12
$warmup = 8
function Get-GlassTiming([double[]] $Samples) {
    $sorted = $Samples.Clone()
    [Array]::Sort($sorted)
    $mid = $sorted.Length / 2
    [ordered]@{
        MedianMs = [Math]::Round(($sorted[$mid - 1] + $sorted[$mid]) / 2, 3)
        P95Ms = [Math]::Round($sorted[[Math]::Ceiling(.95 * $sorted.Length) - 1], 3)
    }
}

function Measure-ControlPreparation($WallpaperBitmap, [single] $Scale) {
    Add-Type -AssemblyName System.Windows.Forms
    $instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    $sceneType = $assembly.GetType('Cove.Scene', $true)
    $scene = [Activator]::CreateInstance($sceneType, $true)
    try {
        $state = $sceneType.GetField('State', $instance).GetValue($scene)
        $setBackground = $sceneType.GetMethod('SetBackground', $instance)
        $act = $sceneType.GetMethod('Act', $instance)
        $command = $assembly.GetType('Cove.Command', $true)
        $open = @([Enum]::Parse($command, 'Network'))
        $close = @([Enum]::Parse($command, 'Close'))
        $fresh = [double[]]::new($rounds)
        $cached = [double[]]::new($rounds)
        for ($i = -$warmup; $i -lt $rounds; $i++) {
            # SetBackground takes ownership and discards both cached panel surfaces.
            $null = $setBackground.Invoke($scene, @($WallpaperBitmap.Clone(), $Scale, $true, $false))
            foreach ($samples in @($fresh, $cached)) {
                $start = [Diagnostics.Stopwatch]::GetTimestamp()
                $null = $act.Invoke($scene, $open)
                $elapsed = [Diagnostics.Stopwatch]::GetElapsedTime($start).TotalMilliseconds
                if ($i -ge 0) { $samples[$i] = $elapsed }
                $state.Advance([single]0.5)
                if ($state.Panel.ToString() -ne 'Controls') { throw 'Missing quick settings.' }
                $null = $act.Invoke($scene, $close)
                $state.Advance([single]0.5)
            }
        }
        [ordered]@{
            Fresh = Get-GlassTiming $fresh
            Cached = Get-GlassTiming $cached
        }
    }
    finally { $scene.Dispose() }
}

function Measure-GlassProfile([int] $Width, [int] $Height, [single] $Scale) {
    try { $wall = $load.Invoke($null, @($source, $Width, $Height)) }
    catch { throw 'The system wallpaper could not be decoded with this build.' }
    try {
        # Match Scene.Physical and the quick-settings / Dock offsets in logical pixels.
        $panel = [Drawing.Rectangle]::Round([Drawing.RectangleF]::new(
            $Width - (362 + 14) * $Scale, 48 * $Scale, 362 * $Scale, $panelHeight * $Scale))
        $dock = [Drawing.Rectangle]::Round([Drawing.RectangleF]::new(
            ($Width - 888 * $Scale) / 2, $Height - (76 + 19) * $Scale, 888 * $Scale, 76 * $Scale))
        $panelArgs = @($wall, $panel, [single](30 * $Scale), $Scale, $clear, $true)
        $dockArgs = @($wall, $dock, [single]($dock.Height * .46), $Scale, $clear, $false)
        $panelMs = [double[]]::new($rounds)
        $dockMs = [double[]]::new($rounds)
        $pairMs = [double[]]::new($rounds)
        $process = [Diagnostics.Process]::GetCurrentProcess()
        $ticksToMs = 1000.0 / [Diagnostics.Stopwatch]::Frequency
        # Warm the identical reflection, timing and disposal path before starting CPU accounting.
        for ($i = -$warmup; $i -lt $rounds; $i++) {
            if ($i -eq 0) { $cpuStart = $process.TotalProcessorTime }
            $panelImage = $dockImage = $null
            try {
                $t0 = [Diagnostics.Stopwatch]::GetTimestamp()
                $panelImage = $bake.Invoke($null, $panelArgs)
                $t1 = [Diagnostics.Stopwatch]::GetTimestamp()
                $dockImage = $bake.Invoke($null, $dockArgs)
                $t2 = [Diagnostics.Stopwatch]::GetTimestamp()
                $slot = [Math]::Max(0, $i)
                $panelMs[$slot] = ($t1 - $t0) * $ticksToMs
                $dockMs[$slot] = ($t2 - $t1) * $ticksToMs
                $pairMs[$slot] = ($t2 - $t0) * $ticksToMs
            }
            finally {
                if ($panelImage) { $panelImage.Dispose() }
                if ($dockImage) { $dockImage.Dispose() }
            }
        }
        $cpuMs = ($process.TotalProcessorTime - $cpuStart).TotalMilliseconds
        [ordered]@{
            Width = $Width
            Height = $Height
            Scale = $Scale
            Panel = Get-GlassTiming $panelMs
            Dock = Get-GlassTiming $dockMs
            Pair = Get-GlassTiming $pairMs
            Controls = Measure-ControlPreparation $wall $Scale
            ProcessCpuTotalMs = [Math]::Round($cpuMs, 3)
            ProcessCpuMsPerPair = [Math]::Round($cpuMs / $rounds, 3)
        }
    }
    finally {
        if ($process) { $process.Dispose() }
        $wall.Dispose()
    }
}

[ordered]@{
    Version = $file.VersionInfo.ProductVersion
    AssemblySHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    WarmupRounds = $warmup
    Rounds = $rounds
    Finish = 0
    PanelDip = @(362, $panelHeight)
    DockDip = @(888, 76)
    Profiles = @(
        Measure-GlassProfile 1440 810 1.25
        Measure-GlassProfile 2160 1215 1.875
    )
} | ConvertTo-Json -Depth 5
