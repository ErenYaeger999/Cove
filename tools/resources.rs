//! External sampler for tools/Measure-Preview.ps1. Never linked into the desktop.
use serde_json::{Value, json};
use std::{
    error::Error,
    io,
    mem::size_of,
    os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle},
    ptr::{null, null_mut},
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::*,
    System::{
        Performance::*, ProcessStatus::*, SystemInformation::GetSystemTimeAsFileTime, Threading::*,
        Time::FileTimeToSystemTime,
    },
};

type Result<T> = std::result::Result<T, Box<dyn Error>>;

struct Gpu {
    query: PDH_HQUERY,
    counter: PDH_HCOUNTER,
    prefix: Vec<u16>,
}
impl Drop for Gpu {
    fn drop(&mut self) {
        unsafe {
            PdhCloseQuery(self.query);
        }
    }
}
impl Gpu {
    fn open(pid: u32) -> Option<Self> {
        unsafe {
            let mut query = null_mut();
            if PdhOpenQueryW(null(), 0, &mut query) != 0 {
                return None;
            }
            let mut gpu = Self {
                query,
                counter: null_mut(),
                prefix: format!("pid_{pid}_").encode_utf16().collect(),
            };
            let path = windows_sys::core::w!(r"\GPU Engine(*)\Utilization Percentage");
            (PdhAddEnglishCounterW(query, path, 0, &mut gpu.counter) == 0).then_some(gpu)
        }
    }
    fn sample(&self) -> Option<f64> {
        unsafe {
            if PdhCollectQueryData(self.query) != 0 {
                return None;
            }
            let (mut bytes, mut count) = (0, 0);
            if PdhGetFormattedCounterArrayW(
                self.counter,
                PDH_FMT_DOUBLE,
                &mut bytes,
                &mut count,
                null_mut(),
            ) != PDH_MORE_DATA
                || bytes == 0
                || bytes > 64 * 1024 * 1024
            {
                return None;
            }
            type Item = PDH_FMT_COUNTERVALUE_ITEM_W;
            // PDH writes the name strings after its aligned array of counter values.
            let mut data = vec![Item::default(); (bytes as usize).div_ceil(size_of::<Item>())];
            if PdhGetFormattedCounterArrayW(
                self.counter,
                PDH_FMT_DOUBLE,
                &mut bytes,
                &mut count,
                data.as_mut_ptr(),
            ) != 0
            {
                return None;
            }
            let base = data.as_ptr() as usize;
            let limit = base + data.len() * size_of::<Item>();
            data.get(..count as usize)?
                .iter()
                .filter_map(|item| {
                    let name = item.szName as usize;
                    if item.FmtValue.CStatus > 1
                        || name < base
                        || !name.is_multiple_of(2)
                        || name > limit.saturating_sub(self.prefix.len() * 2)
                    {
                        return None;
                    }
                    let prefix = std::slice::from_raw_parts(item.szName, self.prefix.len());
                    let value = item.FmtValue.Anonymous.doubleValue;
                    (prefix == self.prefix && (0.0..=100.0).contains(&value)).then_some(value)
                })
                .max_by(f64::total_cmp)
        }
    }
}
struct Process(OwnedHandle);
impl Process {
    fn open(pid: u32) -> Result<Self> {
        unsafe {
            let raw = OpenProcess(
                PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                0,
                pid,
            );
            if raw.is_null() {
                return Err(io::Error::last_os_error().into());
            }
            Ok(Self(OwnedHandle::from_raw_handle(raw)))
        }
    }
    fn check(&self) -> Result<()> {
        if unsafe { WaitForSingleObject(self.0.as_raw_handle(), 0) } != WAIT_TIMEOUT {
            return Err("Process terminated. Discarding partial measurement.".into());
        }
        Ok(())
    }
    fn times(&self) -> Result<(FILETIME, f64)> {
        let [mut started, mut exited, mut kernel, mut user] = [FILETIME::default(); 4];
        if unsafe {
            GetProcessTimes(
                self.0.as_raw_handle(),
                &mut started,
                &mut exited,
                &mut kernel,
                &mut user,
            )
        } == 0
        {
            return Err(io::Error::last_os_error().into());
        }
        Ok((started, (ticks(kernel) + ticks(user)) as f64 / 1e7))
    }
    fn objects(&self, kind: u32) -> Option<u32> {
        unsafe {
            SetLastError(0);
            let count = GetGuiResources(self.0.as_raw_handle(), kind);
            (count != 0 || GetLastError() == 0).then_some(count)
        }
    }
    fn memory(&self) -> Result<PROCESS_MEMORY_COUNTERS_EX2> {
        let size = size_of::<PROCESS_MEMORY_COUNTERS_EX2>() as u32;
        let mut info = PROCESS_MEMORY_COUNTERS_EX2 {
            cb: size,
            ..Default::default()
        };
        if unsafe { K32GetProcessMemoryInfo(self.0.as_raw_handle(), (&raw mut info).cast(), size) }
            == 0
        {
            return Err(io::Error::last_os_error().into());
        }
        if info.cb < size {
            return Err("PROCESS_MEMORY_COUNTERS_EX2 is unavailable.".into());
        }
        Ok(info)
    }
}
fn ticks(t: FILETIME) -> u64 {
    (t.dwHighDateTime as u64) << 32 | t.dwLowDateTime as u64
}
fn utc(time: FILETIME) -> String {
    let mut s = SYSTEMTIME::default();
    unsafe {
        FileTimeToSystemTime(&time, &mut s);
    }
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:07}Z",
        s.wYear,
        s.wMonth,
        s.wDay,
        s.wHour,
        s.wMinute,
        s.wSecond,
        ticks(time) % 10_000_000
    )
}
fn current() -> String {
    let mut time = FILETIME::default();
    unsafe {
        GetSystemTimeAsFileTime(&mut time);
    }
    utc(time)
}
fn rounded(value: f64) -> f64 {
    (value * 1e5).round() / 1e5
}
fn summary(samples: &[f64]) -> Value {
    if samples.is_empty() {
        return Value::Null;
    }
    json!({"Average":rounded(samples.iter().sum::<f64>()/samples.len()as f64),"Peak":rounded(samples.iter().copied().fold(0.,f64::max))})
}
fn main() -> Result<()> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    let [pid, expected, warmup, seconds] = args.as_slice() else {
        return Err("resources PID startFILETIME warmup duration".into());
    };
    let pid = pid.parse::<u32>()?;
    let expected = expected.parse::<u64>()?;
    let warmup = warmup.parse::<u64>()?;
    let seconds = seconds.parse::<u64>()?;
    if warmup > 86400 || !(1..=86400).contains(&seconds) {
        return Err("Invalid duration.".into());
    }
    let process = Process::open(pid)?;
    let (creation, _) = process.times()?;
    if ticks(creation) != expected {
        return Err("PID changed before measurement.".into());
    }
    let logical = unsafe { GetActiveProcessorCount(u16::MAX) };
    if logical == 0 {
        return Err("No logical processors.".into());
    }
    let gpu = Gpu::open(pid);
    thread::sleep(Duration::from_secs(warmup));
    process.check()?;
    gpu.as_ref().and_then(Gpu::sample);
    let (gdi, user) = (process.objects(0), process.objects(1));
    let initial = process.times()?.1;
    let (mut cpu, mut elapsed, mut peak, mut due) = (initial, 0., 0f64, 1);
    let (mut working, mut commit, mut samples) = (vec![], vec![], vec![]);
    let start = current();
    let clock = Instant::now();
    while due <= seconds {
        thread::sleep(Duration::from_secs(due).saturating_sub(clock.elapsed()));
        process.check()?;
        let t = process.times()?.1;
        let after = clock.elapsed().as_secs_f64();
        peak = peak.max(100. * (t - cpu) / (after - elapsed));
        cpu = t;
        elapsed = after;
        let memory = process.memory()?;
        working.push(memory.PrivateWorkingSetSize as f64 / 1048576.);
        commit.push(memory.PrivateUsage as f64 / 1048576.);
        if let Some(s) = gpu.as_ref().and_then(Gpu::sample) {
            samples.push(s);
        }
        due = (due + 1).max(clock.elapsed().as_secs() + 1);
    }
    let end = current();
    let avg = 100. * (cpu - initial) / elapsed;
    let utilization = |n: f64| json!({"Average":rounded(avg/n),"Peak":rounded(peak/n)});
    let result = json!({
        "ProcessId":pid,"ProcessStartUtc":utc(creation),"StartUtc":start,"EndUtc":end,
        "WarmupSeconds":warmup,"RequestedSeconds":seconds,"ElapsedSeconds":rounded(elapsed),
        "LogicalProcessors":logical,"Samples":working.len(),"PrivateWorkingSetMiB":summary(&working),
        "PrivateCommitMiB":summary(&commit),"CpuMachinePercent":utilization(logical as f64),
        "CpuOneCorePercent":utilization(1.),"GpuBusiestEnginePercent":summary(&samples),
        "GpuValidSamples":samples.len(),"GpuMethod":"Busiest valid GPU engine per sample for this process. Missing samples are omitted. Excludes DWM.",
        "GdiObjects":{"Before":gdi,"After":process.objects(0)},"UserObjects":{"Before":user,"After":process.objects(1)}
    });
    process.check()?;
    println!("{}", serde_json::to_string_pretty(&result)?);
    Ok(())
}
