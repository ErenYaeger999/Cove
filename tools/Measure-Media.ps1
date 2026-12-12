#requires -Version 7.6
<#
.SYNOPSIS
Measures two sequential header repaints for one simulated playback change.
.EXAMPLE
pwsh -NoProfile -STA -File .\tools\Measure-Media.ps1 -AssemblyPath .\.local\app\Cove.dll
.NOTES
Use a fresh x64 PowerShell process for each published build. No media session,
window or desktop capture. Timings include the harness loop, GDI+ flush and two
partial Scene.Paint calls. Excludes the media broker, message queue and DWM.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $AssemblyPath)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess -or [Environment]::Version.Major -ne 10 -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run in Windows x64 PowerShell 7.6 on .NET 10 with -STA.'
}
Add-Type -AssemblyName System.Windows.Forms
$file = Get-Item -LiteralPath $AssemblyPath
$assembly = [Reflection.Assembly]::LoadFrom($file.FullName)
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$sceneType = $assembly.GetType('Cove.Scene', $true)
$options = [Activator]::CreateInstance($assembly.GetType('Cove.DesktopOptions', $true), $true)
$options.Desktop = $true
$options.SizeMode = 0
$trackType = $assembly.GetType('Cove.TrackInfo', $true)
$tracks = foreach ($playing in $true, $false) {
    [Activator]::CreateInstance($trackType, @('山海之间', 'Cove', $playing, $true, $true, $true))
}
$setTrack = $sceneType.GetMethod('SetHeaderTrack', $flags)
$paint = $sceneType.GetMethod('Paint', $flags)
$damage = $sceneType.GetProperty('MediaDamage', $flags)
$resources = [Collections.Generic.Stack[IDisposable]]::new()
$count = 500
$times = [double[]]::new($count)
try {
    $screens = foreach ($i in 1, 2) {
        $scene = [Activator]::CreateInstance($sceneType, $true)
        $resources.Push($scene)
        $null = $sceneType.GetMethod('ApplyOptions', $flags).Invoke($scene, @($options))
        $null = $sceneType.GetMethod('SetBackdrop', $flags).Invoke($scene, @($true))
        $wall = [Drawing.Bitmap]::new(2560, 1440, [Drawing.Imaging.PixelFormat]::Format32bppPArgb)
        $null = $sceneType.GetMethod('SetBackground', $flags).Invoke($scene, @($wall, [single]1.25, $true, $false))
        $null = $setTrack.Invoke($scene, @($tracks[0]))
        $surface = [Drawing.Bitmap]::new(2560, 1440, [Drawing.Imaging.PixelFormat]::Format32bppPArgb)
        $resources.Push($surface)
        $g = [Drawing.Graphics]::FromImage($surface)
        $resources.Push($g)
        $null = $paint.Invoke($scene, @($g, $sceneType.GetProperty('HeaderDirty', $flags).GetValue($scene)))
        # The two playback states have the same bounds, so the union is constant.
        [pscustomobject]@{ Scene = $scene; Graphics = $g; PaintArgs = @($g, $damage.GetValue($scene)) }
    }
    for ($i = -100; $i -lt $count; $i++) {
        $argsForTrack = @($tracks[1 - ($i -band 1)])
        $start = [Diagnostics.Stopwatch]::GetTimestamp()
        foreach ($screen in $screens) {
            $null = $setTrack.Invoke($screen.Scene, $argsForTrack)
            $null = $paint.Invoke($screen.Scene, $screen.PaintArgs)
            $screen.Graphics.Flush([Drawing.Drawing2D.FlushIntention]::Sync)
        }
        $ms = [Diagnostics.Stopwatch]::GetElapsedTime($start).TotalMilliseconds
        if ($i -ge 0) { $times[$i] = $ms }
    }
    [Array]::Sort($times)
    $middle = $times.Length / 2
    [ordered]@{
        Version = $file.VersionInfo.ProductVersion
        Screens = $screens.Count
        Samples = $count
        MedianMs = [Math]::Round(($times[$middle - 1] + $times[$middle]) / 2, 4)
        P95Ms = [Math]::Round($times[[Math]::Ceiling(.95 * $count) - 1], 4)
    } | ConvertTo-Json
} finally {
    while ($resources.Count) { $resources.Pop().Dispose() }
}
