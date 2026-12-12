#requires -Version 7.0
<#
.SYNOPSIS
Samples one running Windows process at roughly one-second intervals.
.EXAMPLE
.\tools\Measure-Preview.ps1 -ProcessId 1234 -Seconds 60 -WarmupSeconds 5 -OutputFile .\idle.json
.NOTES
Use 64-bit PowerShell 7 on a serviced Windows 11 22H2 or newer (PROCESS_MEMORY_COUNTERS_EX2).
Results exclude child processes, Explorer, DWM and the sampler. A peak is the largest sample
in this interval. Missing GPU samples are omitted from the GPU mean, never filled with zero.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateRange(1, 2147483647)] [int] $ProcessId,
    [ValidateRange(1, 86400)] [int] $Seconds = 60,
    [ValidateRange(0, 86400)] [int] $WarmupSeconds = 5,
    [ValidateNotNullOrEmpty()] [string] $OutputFile
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Run this script in 64-bit PowerShell 7 on Windows.'
}

# Pin the identity before Add-Type, since first-time compilation may take a few seconds.
# The sampler then keeps one native handle throughout warmup and collection.
$target = [Diagnostics.Process]::GetProcessById($ProcessId)
try { $expectedStart = $target.StartTime.ToUniversalTime() } finally { $target.Dispose() }

# PDH uses the English counter path even on localized Windows.
if (-not ('ElecHub.PreviewProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ElecHub {
    public sealed class PreviewProbe : IDisposable {
        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryCountersEx2 {
            public uint Size, Faults;
            public ulong PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool,
                         PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile,
                         PrivateUsage, PrivateWorkingSetSize, SharedCommitUsage;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

        [DllImport("kernel32.dll", SetLastError=true)]
        static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetProcessTimes(SafeProcessHandle process, out long created,
                                           out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, out MemoryCountersEx2 counters, uint size);
        [DllImport("kernel32.dll")]
        public static extern uint GetActiveProcessorCount(ushort group);
        [DllImport("user32.dll", SetLastError=true)]
        static extern uint GetGuiResources(SafeProcessHandle process, uint kind);
        [DllImport("pdh.dll")]
        static extern uint PdhOpenQueryW(IntPtr source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes,
                                                        out uint count, IntPtr items);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);

        readonly SafeProcessHandle process;
        readonly string prefix;
        IntPtr query, counter;
        public DateTime StartUtc { get; }

        public PreviewProbe(int pid) {
            // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION
            process = OpenProcess(0x101000, false, pid);
            if (process.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            prefix = "pid_" + pid + "_";
            try {
                if (!GetProcessTimes(process, out long created, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                StartUtc = DateTime.FromFileTimeUtc(created);
                if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out query) == 0 &&
                    PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var gpu) == 0)
                    counter = gpu;
            } catch { Dispose(); throw; }
        }
        public void CheckAlive() {
            uint status = WaitForSingleObject(process, 0);
            if (status == 0) throw new InvalidOperationException("Target exited. Discarding incomplete measurement.");
            if (status != 258) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public double CpuSeconds() {
            if (!GetProcessTimes(process, out _, out _, out long kernel, out long user))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (kernel + user) / 10000000.0;
        }
        public MemoryCountersEx2 Memory() {
            uint size = (uint)Marshal.SizeOf<MemoryCountersEx2>();
            if (!K32GetProcessMemoryInfo(process, out var result, size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (result.Size < size)
                throw new NotSupportedException("PROCESS_MEMORY_COUNTERS_EX2 requires an updated Windows 11 22H2 or newer.");
            return result;
        }
        public uint? GuiCount(uint kind) {
            uint n = GetGuiResources(process, kind);
            return n == 0 && Marshal.GetLastWin32Error() != 0 ? (uint?)null : n;
        }
        public double? GpuBusiestPercent() {
            if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
            const uint DoubleFormat = 0x200, MoreData = 0x800007D2;
            uint bytes = 0;
            if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out _, IntPtr.Zero) != MoreData ||
                bytes == 0) return null;
            IntPtr items = Marshal.AllocHGlobal(checked((int)bytes));
            try {
                if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out uint n, items) != 0)
                    return null;
                double? peak = null;
                int stride = Marshal.SizeOf<CounterItem>();
                for (int i = 0; i < n; ++i) {
                    var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(items, i * stride));
                    // PDH_CSTATUS_VALID_DATA or PDH_CSTATUS_NEW_DATA only.
                    if (item.Status > 1 || !(item.Value >= 0 && item.Value <= 100)) continue;
                    string name = Marshal.PtrToStringUni(item.Name);
                    if (name != null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        (!peak.HasValue || item.Value > peak.Value)) peak = item.Value;
                }
                return peak;
            } finally { Marshal.FreeHGlobal(items); }
        }
        public void Dispose() {
            if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
            process.Dispose();
        }
    }
}
'@
}

function Get-PreviewStatistics([System.Collections.Generic.List[double]] $Values) {
    if ($Values.Count -eq 0) { return $null }
    $stats = $Values | Measure-Object -Average -Maximum
    [ordered]@{ Average = [math]::Round($stats.Average, 5); Peak = [math]::Round($stats.Maximum, 5) }
}

$probe = [ElecHub.PreviewProbe]::new($ProcessId)
try {
    if ($probe.StartUtc -ne $expectedStart) { throw 'PID was reused before measurement.' }
    $logical = [ElecHub.PreviewProbe]::GetActiveProcessorCount(0xffff)
    if (-not $logical) { throw 'Cannot determine logical processor count.' }
    $working = [System.Collections.Generic.List[double]]::new()
    $commit = [System.Collections.Generic.List[double]]::new()
    $cpu = [System.Collections.Generic.List[double]]::new()
    $gpu = [System.Collections.Generic.List[double]]::new()

    if ($WarmupSeconds) { Start-Sleep -Seconds $WarmupSeconds }
    $probe.CheckAlive()
    $null = $probe.GpuBusiestPercent() # Prime rate counters before measuring.
    $gdiBefore = $probe.GuiCount(0)
    $userBefore = $probe.GuiCount(1)
    $initialCpu = $previousCpu = $probe.CpuSeconds()
    $previousElapsed = 0.0
    $start = [DateTime]::UtcNow
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $due = 1
    do {
        $wait = $due - $clock.Elapsed.TotalSeconds
        if ($wait -gt 0) { Start-Sleep -Milliseconds ([int][math]::Ceiling(1000 * $wait)) }
        $probe.CheckAlive()
        $currentCpu = $probe.CpuSeconds()
        $elapsed = $clock.Elapsed.TotalSeconds
        $cpu.Add(100 * ($currentCpu - $previousCpu) / ($elapsed - $previousElapsed))
        $memory = $probe.Memory()
        $working.Add($memory.PrivateWorkingSetSize / 1MB)
        $commit.Add($memory.PrivateUsage / 1MB)
        $gpuValue = $probe.GpuBusiestPercent()
        if ($null -ne $gpuValue) { $gpu.Add($gpuValue) }
        $previousCpu = $currentCpu
        $previousElapsed = $elapsed
        # Skip missed deadlines instead of collecting a burst of nearly zero-length samples.
        $due = [math]::Max($due + 1, [int][math]::Floor($elapsed) + 1)
    } while ($due -le $Seconds)
    $gdiAfter = $probe.GuiCount(0)
    $userAfter = $probe.GuiCount(1)
    $probe.CheckAlive()

    # Average CPU is weighted by elapsed time, not by the number of timer callbacks.
    $avgCore = 100 * ($currentCpu - $initialCpu) / $elapsed
    $peakCore = ($cpu | Measure-Object -Maximum).Maximum
    $result = [ordered]@{
        ProcessId = $ProcessId
        ProcessStartUtc = $probe.StartUtc.ToString('o')
        StartUtc = $start.ToString('o')
        EndUtc = $start.AddSeconds($elapsed).ToString('o')
        WarmupSeconds = $WarmupSeconds
        RequestedSeconds = $Seconds
        ElapsedSeconds = [math]::Round($elapsed, 4)
        LogicalProcessors = $logical
        Samples = $cpu.Count
        PrivateWorkingSetMiB = Get-PreviewStatistics $working
        PrivateCommitMiB = Get-PreviewStatistics $commit
        CpuMachinePercent = [ordered]@{ Average = [math]::Round($avgCore / $logical, 5); Peak = [math]::Round($peakCore / $logical, 5) }
        CpuOneCorePercent = [ordered]@{ Average = [math]::Round($avgCore, 5); Peak = [math]::Round($peakCore, 5) }
        GpuBusiestEnginePercent = Get-PreviewStatistics $gpu
        GpuValidSamples = $gpu.Count
        GpuMethod = 'Maximum valid GPU Engine utilization for this PID per interval, across all adapters. Null means no usable counter data. Excludes DWM.'
        GdiObjects = [ordered]@{ Before = $gdiBefore; After = $gdiAfter }
        UserObjects = [ordered]@{ Before = $userBefore; After = $userAfter }
    }
} finally {
    $probe.Dispose()
}
$json = $result | ConvertTo-Json -Depth 4
if ($OutputFile) { Set-Content -LiteralPath $OutputFile -Value $json -Encoding utf8NoBOM }
$json
