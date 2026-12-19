#![cfg_attr(not(test), windows_subsystem = "windows")]
#[cfg(not(windows))]
compile_error!("Cove targets Windows 11 x64.");

mod apps;
mod config;
mod host;
mod motion;
mod os;
mod ui;

use std::{error::Error, path::Path, process::ExitCode};

fn run(args: &[String]) -> Result<i32, Box<dyn Error>> {
    use windows_sys::Win32::UI::HiDpi::*;
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }
    if let [mode, pid, token, which] = args
        && mode == "--taskbar-guard"
        && matches!(which.as_str(), "all" | "primary")
    {
        return Ok(pid
            .parse()
            .map_or(2, |pid| os::taskbar::watch(pid, token, which == "all")));
    }
    let _ole = os::files::Ole::new()?;
    let _com = os::Apartment::init(true)?;
    let mode = args.first().map_or("", String::as_str);
    match args {
        [] | [_]
            if matches!(
                mode,
                "" | "--desktop"
                    | "--preview"
                    | "--controls"
                    | "--tray"
                    | "--startup"
                    | "--restore-taskbar"
                    | "--quit"
                    | "--trial"
            ) =>
        {
            return host::launch(mode);
        }
        [_] if mode == "--test" => host::smoke(None)?,
        [_, path] if mode == "--smoke" => host::smoke(Some(Path::new(path)))?,
        [_, path] if matches!(mode, "--render" | "--render-demo") => {
            host::render(Path::new(path), mode == "--render")?
        }
        [_, kind, path] if mode == "--measure" && matches!(kind.as_str(), "glass" | "media") => {
            host::measure(kind, Path::new(path))?
        }
        [_, kind, seconds, path]
            if mode == "--probe"
                && matches!(kind.as_str(), "idle" | "sweep" | "popup" | "live") =>
        {
            let Ok(seconds @ 1..=3600) = seconds.parse::<u32>() else {
                return Ok(2);
            };
            host::probe(kind, seconds, Path::new(path))?
        }
        _ => return Ok(2),
    }
    Ok(0)
}
fn main() -> ExitCode {
    let args = std::env::args_os()
        .skip(1)
        .map(|a| a.to_string_lossy().to_string())
        .collect::<Vec<_>>();
    match run(&args) {
        Ok(code) => ExitCode::from(code as u8),
        Err(error) => {
            if args.is_empty()
                || args
                    .first()
                    .is_some_and(|v| matches!(v.as_str(), "--desktop" | "--preview" | "--trial"))
            {
                os::message(std::ptr::null_mut(), &format!("无法运行 Cove。\n{error}"));
            }
            eprintln!("Cove: {error}");
            if args.first().is_some_and(|v| v == "--startup") {
                host::startup_log("启动失败")
            }
            ExitCode::FAILURE
        }
    }
}
