//! Visibility is evaluated independently on each physical display, in z-order.
//! A media session or a particular executable name is never required for full screen.
use super::*;
use std::collections::HashSet;

fn covers(r: Bounds, d: Bounds) -> bool {
    r.left <= d.left + 2 && r.top <= d.top + 2 && r.right >= d.right - 2 && r.bottom >= d.bottom - 2
}

fn full_screen(
    screen: Bounds,
    frame: Bounds,
    client: Option<Bounds>,
    style: u32,
    maximized: bool,
) -> bool {
    let framed = style & WS_CAPTION == WS_CAPTION || style & WS_THICKFRAME != 0;
    covers(frame, screen) && !(maximized && framed) && client.map_or(!framed, |c| covers(c, screen))
}

pub fn shell_class(c: &str) -> bool {
    matches!(
        c,
        "Progman"
            | "WorkerW"
            | "Shell_TrayWnd"
            | "Shell_SecondaryTrayWnd"
            | "NotifyIconOverflowWindow"
            | "TopLevelWindowForOverflowXamlIsland"
            | "MultitaskingViewFrame"
            | "XamlExplorerHostIslandWindow"
            | "Windows.UI.Core.CoreWindow.Desktop"
            | "TaskListThumbnailWnd"
            | "ForegroundStaging"
    )
}

pub fn frame(hwnd: HWND) -> Option<Bounds> {
    unsafe {
        let mut rect = RECT::default();
        if DwmGetWindowAttribute(
            hwnd,
            DWMWA_EXTENDED_FRAME_BOUNDS as u32,
            (&raw mut rect).cast(),
            size_of::<RECT>() as u32,
        ) < 0
            && GetWindowRect(hwnd, &mut rect) == 0
        {
            return None;
        }
        (rect.right > rect.left && rect.bottom > rect.top).then(|| rect.into())
    }
}
fn client(hwnd: HWND) -> Option<Bounds> {
    unsafe {
        let mut r = RECT::default();
        if GetClientRect(hwnd, &mut r) == 0 {
            return None;
        }
        SetLastError(0);
        if MapWindowPoints(hwnd, null_mut(), (&raw mut r).cast(), 2) == 0 && GetLastError() != 0 {
            return None;
        }
        Some(r.into())
    }
}

// Windowed games retain the old opt-out behavior. Reading the registry runs on
// a worker, never on a mouse or paint callback.
pub fn games() -> HashSet<String> {
    const ROOT: &str = r"System\GameConfigStore\Children";
    let mut paths = HashSet::new();
    unsafe {
        let mut key = null_mut();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            wide(ROOT).as_ptr(),
            0,
            KEY_ENUMERATE_SUB_KEYS,
            &mut key,
        ) != 0
        {
            return paths;
        }
        for i in 0..16384 {
            let mut buf = [0; 256];
            let mut n = buf.len() as u32;
            if RegEnumKeyExW(
                key,
                i,
                buf.as_mut_ptr(),
                &mut n,
                null(),
                null_mut(),
                null_mut(),
                null_mut(),
            ) != 0
            {
                break;
            }
            if let Some(path) =
                reg_string(&format!("{}\\{}", ROOT, string(&buf)), "MatchedExeFullPath")
                && PathBuf::from(&path).is_absolute()
            {
                paths.insert(path.to_lowercase());
            }
        }
        RegCloseKey(key);
    }
    paths
}
fn game(name: &str, path: &str, games: &HashSet<String>) -> bool {
    let path = path.to_lowercase();
    let lobby = name.eq_ignore_ascii_case("RCLIENT")
        || matches!(
            crate::apps::file_name(&path),
            "leagueclient.exe"
                | "leagueclientux.exe"
                | "leagueclientuxrender.exe"
                | "riotclientservices.exe"
                | "riotclientux.exe"
                | "riotclientuxrender.exe"
                | "wegame.exe"
        );
    !lobby && (name == "RiotWindowClass" || games.contains(&path))
}

#[derive(Debug, Default, PartialEq, Clone, Copy)]
pub enum State {
    #[default]
    Visible,
    Fullscreen,
    WindowedGame,
}
impl State {
    pub fn hidden(self) -> bool {
        self != Self::Visible
    }
}

pub fn read(screens: &[Screen], games: &HashSet<String>) -> Vec<State> {
    let mut results = vec![None; screens.len()];
    unsafe {
        let active = GetForegroundWindow();
        let shell = GetShellWindow();
        let ours = std::process::id();
        for w in all_windows() {
            if results.iter().all(Option::is_some) {
                break;
            }
            if w == shell || IsWindowVisible(w) == 0 || IsIconic(w) != 0 {
                continue;
            }
            let owner = pid(w);
            if owner == 0 || owner == ours {
                continue;
            }
            let ex = GetWindowLongW(w, GWL_EXSTYLE) as u32;
            if ex & WS_EX_TRANSPARENT != 0 || !visible(w) {
                continue;
            }
            let Some(r) = frame(w) else { continue };
            if !screens
                .iter()
                .enumerate()
                .any(|(i, s)| results[i].is_none() && s.bounds.overlaps(r))
            {
                continue;
            }
            let class = class(w);
            if shell_class(&class) {
                continue;
            }
            let style = GetWindowLongW(w, GWL_STYLE) as u32;
            let tool = ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) != 0;
            // Presentation software can give a secondary full-screen canvas
            // a tool style. Small controls and transparent OSDs should not
            // reveal the bars over a player, or hide them over the desktop.
            if tool && w != active && (style & WS_POPUP == 0 || ex & WS_EX_LAYERED != 0) {
                continue;
            }
            for (i, s) in screens.iter().enumerate() {
                if results[i].is_some() || !s.bounds.overlaps(r) {
                    continue;
                }
                if covers(r, s.bounds)
                    && full_screen(s.bounds, r, client(w), style, IsZoomed(w) != 0)
                {
                    results[i] = Some(State::Fullscreen);
                } else if !tool
                    && !(w != active && ex & WS_EX_TOPMOST != 0 && style & WS_CAPTION != WS_CAPTION)
                {
                    let registered = w == active
                        && MonitorFromWindow(w, MONITOR_DEFAULTTONULL) as isize == s.monitor
                        && game(
                            &class,
                            &exe(owner).unwrap_or_default().to_string_lossy(),
                            games,
                        );
                    results[i] = Some(if registered {
                        State::WindowedGame
                    } else {
                        State::Visible
                    });
                }
            }
        }
    }
    results.into_iter().map(Option::unwrap_or_default).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn video_presentation_and_browser_never_depend_on_the_game_catalog() {
        for d in [
            Bounds::new(0, 0, 1920, 1080),
            Bounds::new(-2560, -360, 2560, 1440),
        ] {
            for style in [WS_POPUP, 0, WS_VISIBLE] {
                assert!(full_screen(d, d, Some(d), style, false));
                assert!(full_screen(d, d, None, style, true));
            }
            let mut one = d;
            one.left += 1;
            one.bottom -= 2;
            assert!(full_screen(d, one, Some(one), WS_POPUP, false));
            let mut work = d;
            work.top += 35;
            assert!(!full_screen(d, work, Some(work), WS_POPUP, false));
            assert!(!full_screen(d, d, Some(work), WS_POPUP, false));
            assert!(!full_screen(d, d, Some(d), WS_OVERLAPPEDWINDOW, true));
            assert!(!full_screen(d, d, None, WS_CAPTION, false));
            assert!(State::Fullscreen.hidden());
        }
    }
    #[test]
    fn windowed_game_and_launcher() {
        let set = HashSet::from([r"c:\a.exe".to_string(), r"c:\leagueclient.exe".into()]);
        assert!(game("test", r"C:\A.exe", &set));
        assert!(!game("RCLIENT", r"C:\A.exe", &set));
        assert!(!game("client", r"C:\LeagueClient.exe", &set));
        assert!(game("RiotWindowClass", "", &set));
    }
}
