//! Discovery on a shell STA. The private Taskband value provides hints, never
//! executable paths or native PIDLs. Only verified links and AppsFolder items launch.
use super::*;
use crate::{
    apps::{self, App, Link, Window, hash, same},
    config,
};
use std::{
    collections::{BTreeMap, HashMap, HashSet},
    fs, io,
    os::windows::fs::MetadataExt,
    path::Path,
};
use windows::{
    Win32::{
        Foundation::{HWND as Hwnd, PROPERTYKEY},
        System::Com::{
            CLSCTX_INPROC_SERVER, CoCreateInstance, IPersistFile, StructuredStorage::PROPVARIANT,
        },
        UI::Shell::{PropertiesSystem::*, *},
    },
    core::{BSTR, GUID, Interface, PCWSTR, Result as WinResult},
};
use windows_sys::Win32::Storage::Packaging::Appx::GetApplicationUserModelId;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::IsWindowEnabled;

pub const TASKBAND: &str = r"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
const APPS: &str = r"shell:AppsFolder\";
pub fn app_id_valid(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 128
        && !matches!(s, "." | "..")
        && s.bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"._-!".contains(&b))
}
pub fn verified_exe(path: &str) -> bool {
    !path.starts_with('\\')
        && path.to_lowercase().ends_with(".exe")
        && Path::new(path).is_absolute()
        && Path::new(path).is_file()
}
fn w(data: &[u8], offset: usize) -> Option<usize> {
    Some(u16::from_le_bytes(data.get(offset..offset + 2)?.try_into().ok()?) as usize)
}
fn d(data: &[u8], offset: usize) -> Option<u32> {
    Some(u32::from_le_bytes(
        data.get(offset..offset + 4)?.try_into().ok()?,
    ))
}
fn utf16(data: &[u8]) -> Option<String> {
    String::from_utf16(
        &data
            .as_chunks::<2>()
            .0
            .iter()
            .map(|u| u16::from_le_bytes([u[0], u[1]]))
            .collect::<Vec<_>>(),
    )
    .ok()
}
fn package(item: &[u8]) -> Option<String> {
    if item.len() < 12 || item.get(6..10)? != b"APPS" {
        return None;
    }
    let mut pos = w(item, item.len() - 2)?;
    if pos < 10 || pos != 6 + w(item, 4)? {
        return None;
    }
    while pos + 10 <= item.len() {
        let size = w(item, pos)?;
        if size < 10 {
            return None;
        }
        let block = item.get(pos..pos + size)?;
        if d(block, 4)? == 0xbeef001d {
            if !(16..=270).contains(&size)
                || size % 2 != 0
                || w(block, 8)? != 2
                || w(block, size - 4)? != 0
            {
                return None;
            }
            return utf16(&block[10..size - 4]).filter(|s| app_id_valid(s));
        }
        pos += size;
    }
    None
}
fn shortcut(item: &[u8]) -> Option<String> {
    if item.len() < 52 || item[2] != 0x32 {
        return None;
    }
    let pos = w(item, item.len() - 2)?;
    if pos < 14 {
        return None;
    }
    let size = w(item, pos)?;
    let block = item.get(pos..pos + size)?;
    if size < 50 || w(block, 2)? != 9 || d(block, 4)? != 0xbeef0004 {
        return None;
    }
    for end in (46..=size - 4).step_by(2) {
        if w(block, end)? == 0 {
            return utf16(&block[46..end]);
        }
    }
    None
}
#[derive(Debug, PartialEq)]
enum Pin {
    Package(String),
    File(String),
    Unknown,
}
fn parse(mut data: &[u8]) -> Option<Vec<Pin>> {
    const STORE: [u8; 16] = [
        0x9b, 0xd4, 0x34, 0x42, 0x45, 0x02, 0xf3, 0x4d, 0xb7, 0x80, 0x38, 0x93, 0x94, 0x34, 0x56,
        0xe1,
    ];
    const USER: [u8; 16] = [
        0xc8, 0x27, 0x34, 0x1f, 0x10, 0x5c, 0x10, 0x42, 0xaa, 0x03, 0x2e, 0xe4, 0x52, 0x87, 0xd6,
        0x68,
    ];
    if data.len() > 1024 * 1024 {
        return None;
    }
    let mut pins = vec![];
    while data.len() > 1 {
        if data.len() < 6 || data[0] != 0 || pins.len() >= 512 {
            return None;
        }
        let size = d(data, 1)? as usize;
        if size < 6 || size > data.len() - 6 {
            return None;
        }
        let mut list = &data[5..5 + size];
        data = &data[5 + size..];
        let root = if w(list, 0)? >= 20 && list.len() >= 22 && list[2] == 0x1f {
            &list[4..20]
        } else {
            &[][..]
        };
        let mut last = &[][..];
        while list.len() > 2 {
            let n = w(list, 0)?;
            if n < 3 || n > list.len() - 2 {
                return None;
            }
            (last, list) = list.split_at(n);
        }
        if list != [0, 0] {
            return None;
        }
        pins.push(
            if root == STORE {
                package(last).map(Pin::Package)
            } else if root == USER {
                shortcut(last).map(Pin::File)
            } else {
                None
            }
            .unwrap_or(Pin::Unknown),
        );
    }
    (data == [255]).then_some(pins)
}

const DISPLAY: PROPERTYKEY = PROPERTYKEY {
    fmtid: GUID::from_u128(0xb725f130_47ef_101a_a5f1_02608c9eebac),
    pid: 10,
};
pub const MODEL: PROPERTYKEY = PROPERTYKEY {
    fmtid: GUID::from_u128(0x9f4c2855_9f79_4b39_a8d0_e1d42de1d5f3),
    pid: 5,
};
const TARGET: PROPERTYKEY = PROPERTYKEY {
    fmtid: GUID::from_u128(0xb9b4b3fc_2b51_4a42_b5d8_324146afcf25),
    pid: 2,
};
const ARGUMENTS: PROPERTYKEY = PROPERTYKEY {
    fmtid: GUID::from_u128(0x436f2667_14e2_4feb_b30a_146c53b5b674),
    pid: 100,
};
pub fn property(store: &IPropertyStore, key: PROPERTYKEY) -> Option<String> {
    let value = unsafe { store.GetValue(&key) }.ok()?;
    BSTR::try_from(&value)
        .ok()
        .map(|v| v.to_string())
        .filter(|t| !t.is_empty())
}
fn describe(path: &str, expected: Option<&str>) -> Option<Link> {
    let store: IPropertyStore = unsafe {
        SHGetPropertyStoreFromParsingName(PCWSTR(wide(path).as_ptr()), None, GPS_DEFAULT)
    }
    .ok()?;
    let id = property(&store, MODEL).unwrap_or_default();
    if expected.is_some_and(|v| !same(v, &id)) {
        return None;
    }
    let name = property(&store, DISPLAY).or_else(|| {
        if expected.is_none() {
            Some(Path::new(path).file_stem()?.to_string_lossy().into())
        } else {
            None
        }
    })?;
    if name.trim().is_empty() {
        return None;
    }
    let mut exe = property(&store, TARGET).unwrap_or_default();
    if same(&id, "Microsoft.Windows.Explorer") {
        exe = PathBuf::from(std::env::var_os("SystemRoot")?)
            .join("explorer.exe")
            .to_string_lossy()
            .into()
    }
    if !verified_exe(&exe) {
        exe.clear()
    }
    if expected.is_none()
        && exe.is_empty()
        && (!app_id_valid(&id) || describe(&format!("{APPS}{id}"), Some(&id)).is_none())
    {
        return None;
    }
    Some(Link {
        name,
        exe,
        app_id: id,
        launch: path.into(),
        args: property(&store, ARGUMENTS).unwrap_or_default(),
        ..Default::default()
    })
}
pub fn taskbar_dir() -> PathBuf {
    PathBuf::from(std::env::var_os("APPDATA").unwrap_or_default())
        .join(r"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
}
fn files(dir: &Path) -> Vec<PathBuf> {
    if !dir.is_absolute() {
        return Vec::new();
    }
    fs::read_dir(dir)
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| e.path())
        .filter(|p| {
            p.extension().is_some_and(|e| e.eq_ignore_ascii_case("lnk"))
                && p.symlink_metadata()
                    .is_ok_and(|m| m.is_file() && m.file_attributes() & 0x400 == 0)
        })
        .take(512)
        .collect()
}
pub fn hidden(dir: &Path) -> HashSet<String> {
    config::read::<HashSet<String>>(&dir.join("DockPins/hidden.json"), 131072)
        .unwrap_or_default()
        .into_iter()
        .filter(|v| apps::valid_id(v))
        .collect()
}
pub fn pins(dir: &Path) -> Vec<Link> {
    let links: BTreeMap<_, _> = files(&taskbar_dir())
        .into_iter()
        .map(|p| {
            (
                p.file_name()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .to_uppercase(),
                p,
            )
        })
        .collect();
    let mut paths = Vec::new();
    let mut complete = false;
    if let Some(records) =
        registry(TASKBAND, "Favorites", RRF_RT_REG_BINARY).and_then(|v| parse(&v))
    {
        complete = true;
        for pin in records {
            match pin {
                Pin::Package(id) => paths.push((format!("{APPS}{id}"), Some(id))),
                Pin::File(name) => {
                    if let Some(path) = links.get(&name.to_uppercase()) {
                        paths.push((path.to_string_lossy().into(), None))
                    } else {
                        complete = false
                    }
                }
                Pin::Unknown => complete = false,
            }
        }
    }
    if !complete {
        paths.extend(links.values().map(|p| (p.to_string_lossy().into(), None)))
    }
    let hidden = hidden(dir);
    let mut seen = HashSet::new();
    let mut result = Vec::new();
    for (path, expected) in paths {
        if seen.insert(path.to_uppercase())
            && let Some(mut link) = describe(&path, expected.as_deref())
        {
            link.hidden = hidden.contains(&hash(&link.key()));
            result.push(link);
        }
    }
    let mut local = files(&dir.join("DockPins"));
    local.sort_by_key(|p| p.metadata().and_then(|m| m.created()).ok());
    for p in local.into_iter().take(256) {
        if !apps::valid_id(&p.file_stem().unwrap_or_default().to_string_lossy()) {
            continue;
        }
        let Some(mut link) = describe(&p.to_string_lossy(), None) else {
            continue;
        };
        if result.iter().any(|a| !a.hidden && a.same_target(&link)) {
            continue;
        }
        link.name = Path::new(&link.exe)
            .file_stem()
            .map(|s| s.to_string_lossy().into_owned())
            .or_else(|| {
                describe(&format!("{APPS}{}", link.app_id), Some(&link.app_id)).map(|p| p.name)
            })
            .unwrap_or_else(|| "应用".into());
        link.local = true;
        result.push(link);
    }
    result
}

pub fn identity(pid: u32) -> (String, String) {
    let Some(handle) = Handle::process(pid, PROCESS_QUERY_LIMITED_INFORMATION) else {
        return Default::default();
    };
    let exe = image_path(handle.0)
        .unwrap_or_default()
        .to_string_lossy()
        .to_string();
    let mut buf = [0; 256];
    let mut n = buf.len() as u32;
    let id = if unsafe { GetApplicationUserModelId(handle.0, &mut n, buf.as_mut_ptr()) } == 0 {
        string(&buf)
    } else {
        String::new()
    };
    (exe, id)
}
fn name(exe: &str, class: &str) -> Option<String> {
    let stem = Path::new(exe)
        .file_stem()
        .and_then(|s| s.to_str())
        .unwrap_or_default();
    Some(
        match stem.to_lowercase().as_str() {
            "shellexperiencehost"
            | "shellhost"
            | "startmenuexperiencehost"
            | "searchhost"
            | "searchapp"
            | "textinputhost"
            | "lockapp"
            | "widgets"
            | "dwm" => return None,
            "explorer" if !matches!(class, "CabinetWClass" | "ExploreWClass") => return None,
            "explorer" => "文件资源管理器",
            "msedge" => "Microsoft Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            "windowsterminal" => "终端",
            "cmd" => "命令提示符",
            "pwsh" | "powershell" => "PowerShell",
            "systemsettings" => "设置",
            "notepad" => "记事本",
            "mspaint" => "画图",
            "calc" | "calculatorapp" => "计算器",
            "taskmgr" => "任务管理器",
            "code" => "VS Code",
            "devenv" => "Visual Studio",
            "winword" => "Word",
            "powerpnt" => "PowerPoint",
            "wechat" | "weixin" => "微信",
            "" | "applicationframehost" => "应用",
            _ => stem,
        }
        .chars()
        .take(40)
        .collect(),
    )
}
fn candidate(h: HWND) -> bool {
    unsafe {
        if h.is_null()
            || h == GetShellWindow()
            || IsWindowVisible(h) == 0
            || GetAncestor(h, GA_ROOT) != h
        {
            return false;
        }
        let ex = GetWindowLongW(h, GWL_EXSTYLE) as u32;
        ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) == 0
            && (ex & WS_EX_APPWINDOW != 0
                || GetWindow(h, GW_OWNER).is_null() && GetWindowTextLengthW(h) > 0)
            && visible(h)
    }
}
pub fn matches_window(w: &Window) -> bool {
    let h = w.hwnd as HWND;
    w.pid != 0 && pid(h) == w.pid && candidate(h)
}
pub fn windows() -> Vec<Window> {
    unsafe extern "system" fn find_child(hwnd: HWND, data: LPARAM) -> i32 {
        let id = pid(hwnd);
        let out = unsafe { &mut *(data as *mut u32) };
        if id != 0 && id != *out && class(hwnd) == "Windows.UI.Core.CoreWindow" {
            *out = id;
            0
        } else {
            1
        }
    }
    let mut cache = HashMap::new();
    let mut results = Vec::new();
    unsafe {
        let active = GetForegroundWindow();
        let root = GetAncestor(active, GA_ROOTOWNER);
        for h in all_windows() {
            let owner = pid(h);
            if owner == 0 || owner == std::process::id() || !candidate(h) {
                continue;
            }
            let c = class(h);
            if c.is_empty() || visibility::shell_class(&c) {
                continue;
            }
            let mut id = owner;
            if c == "ApplicationFrameWindow" {
                EnumChildWindows(h, Some(find_child), (&raw mut id) as isize);
            }
            let (exe, model) = cache.entry(id).or_insert_with(|| identity(id));
            let Some(name) = name(exe, &c) else { continue };
            let app_id = SHGetPropertyStoreForWindow::<IPropertyStore>(Hwnd(h))
                .ok()
                .and_then(|v| property(&v, MODEL))
                .unwrap_or_else(|| model.clone());
            results.push(Window {
                hwnd: h as isize,
                pid: owner,
                name,
                exe: exe.clone(),
                app_id,
                active: h == active || h == root,
                ..Default::default()
            })
        }
    }
    results
}

pub fn activate(w: &Window, minimize: bool) -> bool {
    if !matches_window(w) {
        return false;
    }
    let h = w.hwnd as HWND;
    unsafe {
        if minimize && GetAncestor(GetForegroundWindow(), GA_ROOTOWNER) == h {
            return ShowWindowAsync(h, SW_MINIMIZE) != 0;
        }
        if IsIconic(h) != 0 {
            ShowWindowAsync(h, SW_RESTORE);
        }
        let popup = GetLastActivePopup(h);
        let target =
            if popup != h && pid(popup) == w.pid && visible(popup) && IsWindowEnabled(popup) != 0 {
                popup
            } else {
                h
            };
        SetForegroundWindow(target) != 0
    }
}
pub fn close(w: &Window) -> bool {
    matches_window(w) && unsafe { PostMessageW(w.hwnd as HWND, WM_CLOSE, 0, 0) != 0 }
}

struct Item(*mut Common::ITEMIDLIST);
impl Item {
    fn parse(target: &str) -> WinResult<Self> {
        let mut p = null_mut();
        unsafe {
            SHParseDisplayName(PCWSTR(wide(target).as_ptr()), None, &mut p, 0, None)?;
        }
        Ok(Self(p))
    }
}
impl Drop for Item {
    fn drop(&mut self) {
        unsafe { windows_sys::Win32::System::Com::CoTaskMemFree(self.0.cast()) }
    }
}
fn make_link(path: &Path, target: &str, id: &str, args: &str) -> WinResult<()> {
    unsafe {
        let link: IShellLinkW = CoCreateInstance(&ShellLink, None, CLSCTX_INPROC_SERVER)?;
        if target.starts_with(APPS) {
            let item = Item::parse(target)?;
            link.SetIDList(item.0)?;
        } else {
            link.SetPath(PCWSTR(wide(target).as_ptr()))?;
        }
        if !args.is_empty() {
            link.SetArguments(PCWSTR(wide(args).as_ptr()))?
        }
        if !id.is_empty() {
            let store: IPropertyStore = link.cast()?;
            store.SetValue(&MODEL, &PROPVARIANT::from(id))?;
            store.Commit()?;
        }
        link.cast::<IPersistFile>()?
            .Save(PCWSTR(wide(path).as_ptr()), true)
    }
}
fn install_link(path: &Path, target: &str, id: &str, args: &str) -> io::Result<()> {
    let tmp = path.with_extension(format!("{}-{}.tmp.lnk", std::process::id(), now()));
    if tmp.exists() {
        return Err(io::ErrorKind::AlreadyExists.into());
    }
    let result = (|| {
        make_link(&tmp, target, id, args).map_err(io::Error::other)?;
        let actual = describe(&tmp.to_string_lossy(), None).ok_or(io::ErrorKind::InvalidData)?;
        if (!target.starts_with(APPS) && !same(&actual.exe, target))
            || (!id.is_empty() && !same(&actual.app_id, id))
            || actual.args != args
        {
            return Err(io::ErrorKind::InvalidData.into());
        }
        // Do not replace a shortcut another copy created during verification.
        if unsafe {
            windows_sys::Win32::Storage::FileSystem::MoveFileW(
                wide(&tmp).as_ptr(),
                wide(path).as_ptr(),
            )
        } == 0
        {
            return Err(io::Error::last_os_error());
        }
        Ok(())
    })();
    if result.is_err() {
        let _ = fs::remove_file(tmp);
    }
    result
}
fn registered(app: &App) -> bool {
    app.app_id().contains('!') && app_id_valid(app.app_id())
}
fn command_host(app: &App) -> bool {
    let id = app.app_id().to_lowercase();
    id.starts_with("microsoft.windowsterminal")
        || id.starts_with("microsoft.powershell")
        || matches!(
            apps::file_name(app.exe()).to_lowercase().as_str(),
            "cmd.exe"
                | "powershell.exe"
                | "pwsh.exe"
                | "wscript.exe"
                | "cscript.exe"
                | "windowsterminal.exe"
                | "wt.exe"
                | "wsl.exe"
        )
}
fn profile(args: &str) -> Option<Vec<String>> {
    if args.trim().is_empty() {
        return Some(vec![]);
    }
    if args.contains(['\0', '\n', '\r', '%']) || !args.matches('"').count().is_multiple_of(2) {
        return None;
    }
    let mut n = 0;
    let tokens: Vec<String> = unsafe {
        let argv = windows_sys::Win32::UI::Shell::CommandLineToArgvW(
            wide(format!("app.exe {args}")).as_ptr(),
            &mut n,
        );
        if argv.is_null() {
            return None;
        }
        let tokens = std::slice::from_raw_parts(argv, n as usize)
            .iter()
            .skip(1)
            .map(|p| PCWSTR(*p).to_string().unwrap_or_default())
            .collect();
        LocalFree(argv.cast());
        tokens
    };
    let mut it = tokens.iter();
    while let Some(arg) = it.next() {
        let (name, value) = if let Some(pair) = arg.split_once('=') {
            pair
        } else {
            (arg.as_str(), it.next()?.as_str())
        };
        if !matches!(
            name,
            "--profile" | "--profile-directory" | "--user-data-dir" | "-profile" | "-P"
        ) || value.trim().is_empty()
            || value.starts_with('-')
            || value.contains('"')
            || matches!(name, "--user-data-dir" | "-profile") && !Path::new(value).is_absolute()
        {
            return None;
        }
    }
    (!tokens.is_empty()).then_some(tokens)
}
pub fn can_start(app: &App, with_files: bool) -> bool {
    if app.group() || app.ambiguous {
        return false;
    }
    if !with_files && app.pin.is_some() && !app.needs_profile {
        return true;
    }
    let args = app.pin.as_ref().map_or("", |p| p.args.trim());
    if (with_files || !args.is_empty()) && command_host(app) {
        return false;
    }
    if args.is_empty() {
        return !app.needs_profile && (registered(app) || verified_exe(app.exe()));
    }
    !registered(app)
        && verified_exe(app.exe())
        && !same(apps::file_name(app.exe()), "explorer.exe")
        && profile(args).is_some()
}
pub fn can_pin(app: &App) -> bool {
    !app.group() && apps::valid_id(&app.id) && (app.pinned() || can_start(app, false))
}
pub fn toggle_pin(dir: &Path, app: &App) -> io::Result<()> {
    if !can_pin(app) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let folder = dir.join("DockPins");
    fs::create_dir_all(&folder)?;
    if let Some(link) = &app.pin {
        if link.local {
            let path = Path::new(&link.launch);
            if path.parent() != Some(&folder)
                || !path
                    .extension()
                    .is_some_and(|s| s.eq_ignore_ascii_case("lnk"))
                || !apps::valid_id(&path.file_stem().unwrap_or_default().to_string_lossy())
                || !describe(&link.launch, None).is_some_and(|p| p.same_target(link))
            {
                return Err(io::ErrorKind::InvalidData.into());
            }
            return fs::remove_file(path);
        }
        let mut excluded = hidden(dir);
        let key = hash(&link.key());
        if app.pinned() {
            excluded.insert(key);
        } else {
            excluded.remove(&key);
        }
        return config::save(&folder.join("hidden.json"), &excluded, 131072);
    }
    if !app.windows.first().is_some_and(matches_window) {
        return Err(io::ErrorKind::NotFound.into());
    }
    let target = if registered(app) {
        format!("{APPS}{}", app.app_id())
    } else {
        app.exe().to_string()
    };
    if !app.app_id().is_empty() && !app_id_valid(app.app_id()) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let mut path = folder.join(format!("{}.lnk", app.id));
    if path.exists() {
        path = folder.join(format!("{}.lnk", hash(&format!("{}-{}", app.key, now()))));
    }
    install_link(&path, &target, app.app_id(), "")
}
pub fn start(app: &App, files: &[PathBuf], owner: HWND) -> bool {
    if !can_start(app, !files.is_empty()) || files.iter().any(|p| !p.is_absolute() || !p.is_file())
    {
        return false;
    }
    if let Some(link) = &app.pin {
        if link.launch.to_lowercase().ends_with(".lnk")
            && !describe(&link.launch, None).is_some_and(|l| l.same_target(link))
        {
            return false;
        }
        if files.is_empty() {
            return open(owner, &link.launch);
        }
    }
    if registered(app) {
        if files.is_empty() {
            return open(owner, format!("{APPS}{}", app.app_id()));
        }
        return (|| -> WinResult<()> {
            let ids = files
                .iter()
                .map(|f| Item::parse(&f.to_string_lossy()))
                .collect::<WinResult<Vec<_>>>()?;
            unsafe {
                let array = SHCreateShellItemArrayFromIDLists(
                    &ids.iter().map(|p| p.0.cast_const()).collect::<Vec<_>>(),
                )?;
                let manager: IApplicationActivationManager = CoCreateInstance(
                    &ApplicationActivationManager,
                    None,
                    windows::Win32::System::Com::CLSCTX_LOCAL_SERVER,
                )?;
                manager.ActivateForFile(
                    PCWSTR(wide(app.app_id()).as_ptr()),
                    &array,
                    windows::core::w!("open"),
                )?;
            }
            Ok(())
        })()
        .is_ok();
    }
    if !verified_exe(app.exe()) {
        return false;
    }
    let Some(args) = profile(app.pin.as_ref().map_or("", |l| l.args.as_str())) else {
        return false;
    };
    let mut cmd = std::process::Command::new(app.exe());
    cmd.args(args);
    if let Some(file) = files.first()
        && same(apps::file_name(app.exe()), "explorer.exe")
    {
        cmd.arg("/select,").arg(file);
    } else {
        cmd.args(files);
    }
    cmd.spawn().is_ok()
}

const RUN: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
fn approved(group: &str, entry: &str) -> bool {
    registry(
        &format!(r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\{group}"),
        entry,
        RRF_RT_ANY,
    )
    .is_none_or(|bytes| matches!(d(&bytes, 0), Some(2 | 6)))
}
fn startup_link() -> Option<PathBuf> {
    let root = PathBuf::from(std::env::var_os("APPDATA")?);
    root.is_absolute()
        .then(|| root.join(r"Microsoft\Windows\Start Menu\Programs\Startup\Cove.lnk"))
}
fn ours(path: &Path, exe: &str) -> bool {
    path.symlink_metadata()
        .is_ok_and(|m| m.file_attributes() & 0x400 == 0)
        && describe(&path.to_string_lossy(), None)
            .is_some_and(|p| same(&p.exe, exe) && p.args == "--startup")
}
fn legacy(exe: &str) -> bool {
    reg_string(RUN, "Cove").is_some_and(|s| same(&s, &format!("\"{exe}\" --startup")))
}
pub fn startup(migrate: bool) -> bool {
    let Ok(exe) = std::env::current_exe() else {
        return false;
    };
    let exe = exe.to_string_lossy();
    let old = approved("Run", "Cove") && legacy(&exe);
    if old && migrate {
        let _ = set_startup(true);
    }
    old || approved("StartupFolder", "Cove.lnk") && startup_link().is_some_and(|p| ours(&p, &exe))
}
pub fn set_startup(enabled: bool) -> io::Result<()> {
    let exe = std::env::current_exe()?.to_string_lossy().to_string();
    let path = startup_link().ok_or(io::ErrorKind::NotFound)?;
    if enabled {
        if !approved("StartupFolder", "Cove.lnk")
            || reg_string(RUN, "Cove").is_some() && (!legacy(&exe) || !approved("Run", "Cove"))
        {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        if !path.exists() {
            fs::create_dir_all(path.parent().unwrap())?;
            install_link(&path, &exe, "", "--startup")?
        }
        if !ours(&path, &exe) {
            return Err(io::ErrorKind::AlreadyExists.into());
        }
    } else if ours(&path, &exe) {
        fs::remove_file(&path)?;
    }
    if legacy(&exe) {
        unsafe {
            RegDeleteKeyValueW(HKEY_CURRENT_USER, wide(RUN).as_ptr(), wide("Cove").as_ptr());
        }
        if legacy(&exe) {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
    }
    Ok(())
}

fn document_path(path: &str) -> bool {
    if path.len() < 4
        || !path.as_bytes()[0].is_ascii_alphabetic()
        || &path.as_bytes()[1..3] != b":\\"
        || path[3..].contains([':', '/', '*', '?', '"', '<', '>', '|'])
        || path.chars().any(char::is_control)
    {
        return false;
    }
    for part in path[3..].split('\\') {
        if part.is_empty() || part.encode_utf16().count() > 255 || part.ends_with([' ', '.']) {
            return false;
        }
        let name = part
            .split('.')
            .next()
            .unwrap_or("")
            .trim_end()
            .to_uppercase();
        if matches!(
            name.as_str(),
            "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
        ) || (name.starts_with("COM") || name.starts_with("LPT"))
            && name.chars().count() == 4
            && "0123456789¹²³".contains(name.chars().last().unwrap())
        {
            return false;
        }
    }
    matches!(
        path.rsplit('.')
            .next()
            .unwrap_or("")
            .to_lowercase()
            .as_str(),
        "txt"
            | "md"
            | "log"
            | "csv"
            | "json"
            | "xml"
            | "pdf"
            | "rtf"
            | "doc"
            | "docx"
            | "xls"
            | "xlsx"
            | "ppt"
            | "pptx"
            | "odt"
            | "ods"
            | "odp"
            | "png"
            | "jpg"
            | "jpeg"
            | "gif"
            | "bmp"
            | "webp"
            | "heic"
            | "tif"
            | "tiff"
            | "mp3"
            | "wav"
            | "flac"
            | "m4a"
            | "mp4"
            | "mov"
            | "mkv"
            | "avi"
            | "webm"
    )
}
pub fn local_doc(path: &str) -> bool {
    if !document_path(path)
        || !matches!(
            unsafe {
                windows_sys::Win32::Storage::FileSystem::GetDriveTypeW(wide(&path[..3]).as_ptr())
            },
            2 | 3
        )
    {
        return false;
    }
    let mut checked = PathBuf::from(&path[..3]);
    for part in path[3..].split('\\') {
        checked.push(part);
        let Ok(m) = checked.symlink_metadata() else {
            return false;
        };
        if m.file_attributes() & (0x400 | 0x1000 | 0x40) != 0 {
            return false;
        }
    }
    checked.is_file()
}
fn doc_item(list: &Common::IObjectArray, i: u32) -> Option<String> {
    unsafe {
        if let Ok(link) = list.GetAt::<IShellLinkW>(i) {
            let mut path = [0; 260];
            link.GetPath(&mut path, null_mut(), 4).ok()?;
            return (path[258] == 0).then(|| string(&path));
        }
        let item = list.GetAt::<IShellItem>(i).ok()?;
        let p = item.GetDisplayName(SIGDN_FILESYSPATH).ok()?;
        let text = p.to_string().ok();
        windows_sys::Win32::System::Com::CoTaskMemFree(p.0.cast());
        text
    }
}
pub fn recent(app: &App) -> Vec<String> {
    let mut result = Vec::<String>::new();
    if !can_start(app, true) || !app_id_valid(app.app_id()) {
        return result;
    }
    unsafe {
        let Ok(lists) = CoCreateInstance::<_, IApplicationDocumentLists>(
            &ApplicationDocumentLists,
            None,
            CLSCTX_INPROC_SERVER,
        ) else {
            return result;
        };
        if lists.SetAppID(PCWSTR(wide(app.app_id()).as_ptr())).is_err() {
            return result;
        }
        for kind in [ADLT_RECENT, ADLT_FREQUENT] {
            let Ok(list) = lists.GetList::<Common::IObjectArray>(kind, 4) else {
                continue;
            };
            for i in 0..list.GetCount().unwrap_or(0).min(4) {
                if let Some(path) = doc_item(&list, i)
                    && !result.iter().any(|x| same(x, &path))
                    && local_doc(&path)
                {
                    result.push(path);
                }
                if result.len() == 4 {
                    return result;
                }
            }
        }
    }
    result
}

// Explorer may supply owner-drawn menus. Keep forwarding live only while
// TrackPopupMenuEx dispatches messages, with no mutable application borrow.
thread_local! {
    static MENU:std::cell::RefCell<Option<(isize,IContextMenu)>>=const{std::cell::RefCell::new(None)};
}
pub fn menu_message(hwnd: HWND, msg: u32, wp: usize, lp: isize) -> Option<isize> {
    use windows::Win32::Foundation::{LPARAM, LRESULT, WPARAM};
    if !matches!(
        msg,
        WM_DRAWITEM | WM_MEASUREITEM | WM_MENUCHAR | WM_INITMENUPOPUP
    ) || matches!(msg, WM_DRAWITEM | WM_MEASUREITEM) && wp != 0
    {
        return None;
    }
    let (id, menu) = MENU.with(|m| m.borrow().clone())?;
    if id != hwnd as isize {
        return None;
    }
    unsafe {
        if let Ok(m) = menu.cast::<IContextMenu3>() {
            let mut r = LRESULT(0);
            m.HandleMenuMsg2(msg, WPARAM(wp), LPARAM(lp), Some(&mut r))
                .ok()?;
            return Some(r.0);
        }
        if msg == WM_MENUCHAR {
            return None;
        }
        menu.cast::<IContextMenu2>()
            .ok()?
            .HandleMenuMsg(msg, WPARAM(wp), LPARAM(lp))
            .ok()?;
        Some((msg != WM_INITMENUPOPUP) as isize)
    }
}
pub fn shell_menu(owner: HWND, point: POINT, app: &App) -> WinResult<()> {
    let target = if let Some(pin) = &app.pin {
        pin.launch.clone()
    } else if registered(app) {
        format!("{APPS}{}", app.app_id())
    } else {
        app.exe().into()
    };
    unsafe {
        let item: IShellItem = SHCreateItemFromParsingName(PCWSTR(wide(&target).as_ptr()), None)?;
        let menu: IContextMenu = item.BindToHandler(None, &BHID_SFUIObject)?;
        let popup = CreatePopupMenu();
        if popup.is_null() {
            return Err(windows::core::Error::from_thread());
        }
        let query = menu.QueryContextMenu(
            windows::Win32::UI::WindowsAndMessaging::HMENU(popup),
            0,
            1,
            0x7fff,
            if key(16) {
                CMF_EXTENDEDVERBS
            } else {
                CMF_NORMAL
            },
        );
        if query.is_err() {
            DestroyMenu(popup);
            return query.ok();
        }
        MENU.with(|m| *m.borrow_mut() = Some((owner as isize, menu.clone())));
        SetForegroundWindow(owner);
        let id = TrackPopupMenuEx(
            popup,
            TPM_RETURNCMD | TPM_RIGHTBUTTON,
            point.x,
            point.y,
            owner,
            null(),
        );
        MENU.with(|m| m.borrow_mut().take());
        DestroyMenu(popup);
        if !(1..=0x7fff).contains(&id) {
            return Ok(());
        }
        let offset = (id - 1) as usize;
        let command = CMINVOKECOMMANDINFOEX {
            cbSize: size_of::<CMINVOKECOMMANDINFOEX>() as u32,
            fMask: 0x20004000
                | if key(16) { 0x10000000 } else { 0 }
                | if key(17) { 0x40000000 } else { 0 },
            hwnd: Hwnd(owner),
            lpVerb: windows::core::PCSTR(offset as *const u8),
            lpVerbW: PCWSTR(offset as *const u16),
            nShow: SW_SHOWNORMAL,
            ptInvoke: windows::Win32::Foundation::POINT {
                x: point.x,
                y: point.y,
            },
            ..Default::default()
        };
        menu.InvokeCommand((&raw const command).cast())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn malformed_order_never_becomes_a_target() {
        assert!(parse(&[255]).unwrap().is_empty());
        for n in 0..300 {
            let mut bytes = vec![0u8; n];
            if n >= 6 {
                bytes[1..5].copy_from_slice(&((n - 6) as u32).to_le_bytes());
                bytes[n - 1] = 255;
            }
            assert!(parse(&bytes).is_none());
        }
        for id in [".", "..", "../a", r"foo\bar", "x:!", ""] {
            assert!(!app_id_valid(id))
        }
        assert!(app_id_valid("Test_1.A-b!App"));
    }
    #[test]
    fn documents_and_profiles() {
        for bad in [
            r"\\host\a.pdf",
            r"C:\a\..\b.md",
            r"C:\x.cmd",
            r"C:\a.url",
            r"C:\NUL.txt",
            r"C:\2\COM1.log",
            r"C:\relative:s.txt",
        ] {
            assert!(!document_path(bad))
        }
        assert!(document_path(r"C:\文档\调研.pdf"));
        assert_eq!(
            profile(r#"--profile-directory="Profile 1""#).unwrap(),
            vec!["--profile-directory=Profile 1"]
        );
        assert!(profile("--user-data-dir=relative").is_none());
        assert!(profile("--profile=%1").is_none());
        assert!(profile("-c exit").is_none());
    }
    #[test]
    fn shortcut_roundtrip_and_no_overwrite() {
        let _com = Apartment::init(true).unwrap();
        let dir = std::env::temp_dir().join(format!("Cove-link-{}-{}", std::process::id(), now()));
        fs::create_dir(&dir).unwrap();
        let link = dir.join("Cove.lnk");
        let exe = std::env::current_exe()
            .unwrap()
            .to_string_lossy()
            .to_string();
        install_link(&link, &exe, "", "--startup").unwrap();
        assert!(ours(&link, &exe));
        assert!(install_link(&link, &exe, "", "--preview").is_err());
        assert!(ours(&link, &exe));
        fs::remove_file(link).unwrap();
        fs::remove_dir(dir).unwrap();
    }
}
