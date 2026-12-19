//! Diagnostics use the same message queue, layout, rasterizer, input masks and
//! windows as the app. No Explorer lease, global input injection or config writes.
use super::*;
use serde_json::json;
use std::time::Instant;
pub fn render(dir: &Path, live: bool) -> ResultBox<()> {
    let (s, wall, k) = if live {
        let dir = config::home();
        let mut s = Shared::new(Options::load(&dir));
        s.options.desktop = false;
        s.tiles = Tile::load(&dir);
        s.status = devices::snapshot();
        s.bin_full = image::recycle_full().unwrap_or(false);
        let raw = apps::group(shell::pins(&dir), shell::windows(), &[]);
        for a in &raw {
            if let Some(icon) = image::app_icon(a) {
                s.icons.insert(a.key.clone(), icon);
            }
        }
        s.apps = Order::load(&dir).project(&raw);
        let wall = s
            .options
            .wallpaper_path
            .clone()
            .or_else(image::system_path)
            .and_then(|path| image::wallpaper(&path, 1440, 810).ok())
            .unwrap_or_else(|| ui::sample::waves(1440, 810));
        (s, wall, 1.25)
    } else {
        (ui::sample::demo(), ui::sample::waves(1680, 960), 1.5)
    };
    ui::sample::render(dir, s, wall, k, !live)?;
    welcome::render(&dir.join("welcome.png"))
}
fn require(passed: bool, reason: &'static str) -> ResultBox<()> {
    if passed { Ok(()) } else { Err(reason.into()) }
}
fn write(path: &Path, report: serde_json::Value) -> ResultBox<()> {
    if let Some(p) = path.parent().filter(|p| !p.as_os_str().is_empty()) {
        std::fs::create_dir_all(p)?
    }
    std::fs::write(path, serde_json::to_vec_pretty(&report)?)?;
    Ok(())
}
impl Cove {
    fn synthetic_click(&mut self, cmd: Action) -> ResultBox<()> {
        let p = self.anchor(0, cmd);
        let v = &self.views[0];
        let h = if v.scene.pane == Pane::None {
            v.main()
        } else {
            v.panel()
        };
        let b = client(h).ok_or("missing client rectangle")?;
        let l = ((p.x - b.left) as u16 as isize) | (((p.y - b.top) as u16 as isize) << 16);
        unsafe {
            SendMessageW(h, WM_LBUTTONDOWN, 1, l);
            SendMessageW(h, WM_LBUTTONUP, 0, l);
        }
        self.receive()?;
        self.paint()?;
        Ok(())
    }
    fn exercise(&mut self) -> ResultBox<serde_json::Value> {
        self.paint()?;
        let initial = self.views[0].layers_visible();
        require(
            initial == [true, true, true, true, false, false],
            "desktop input planes did not appear",
        )?;
        require(
            self.views[0].drop_target.is_some(),
            "OLE registration failed",
        )?;
        let first = self.views[0].scene.dock.tile(0).mid();
        require(
            self.views[0].scene.hit(first, &self.s) == Action::StartMenu,
            "Windows button does not target Start",
        )?;
        self.synthetic_click(Action::Menu)?;
        require(self.menu.is_some(), "header menu missing")?;
        self.synthetic_click(Action::StartMenu)?;
        require(self.empty(), "Windows button opened a Cove menu")?;
        self.notice(Notice::Media(Some(ui::sample::music())));
        self.paint()?;
        let area = self.views[0]
            .scene
            .header_hits
            .iter()
            .find(|v| v.1 == Action::Media)
            .ok_or("media title missing")?
            .0;
        let point = self.at(0, area.mid());
        require(
            self.views[0]
                .mask_pixel(point, Layer::Header)
                .is_some_and(|a| a > 0),
            "media hit mask not live",
        )?;
        self.notice(Notice::Media(None));
        self.paint()?;
        require(
            self.views[0].mask_pixel(point, Layer::Header) == Some(0),
            "orphan media hit mask",
        )?;
        let dock = self.views[0].scene.dock;
        let index = dock.settings();
        let center = self.at(0, dock.tile(index).mid());
        self.pointer(center);
        self.frame()?;
        let d = self.views[0].scene.dock;
        let raised = self.at(
            0,
            Point {
                x: d.center(index),
                y: d.plate().y - 4.,
            },
        );
        require(
            self.views[0]
                .mask_pixel(raised, Layer::Dock)
                .is_some_and(|a| a > 0),
            "raised icon not clickable",
        )?;
        let adjacent = self.at(
            0,
            Point {
                x: d.center(index - 1),
                y: d.plate().y - 4.,
            },
        );
        require(
            self.views[0].mask_pixel(adjacent, Layer::Dock) == Some(0),
            "shadow intercepted clicks",
        )?;
        self.pointer(POINT::default());
        self.frame()?;
        require(
            self.views[0]
                .mask_pixel(raised, Layer::Dock)
                .is_none_or(|a| a == 0),
            "stale icon hit outside dock",
        )?;
        self.synthetic_click(Action::Settings)?;
        require(
            self.views[0].scene.pane == Pane::Appearance,
            "dock mouse routing failed",
        )?;
        for pane in [
            Pane::Desktop,
            Pane::Gestures,
            Pane::Updates,
            Pane::Wallpaper,
            Pane::Appearance,
        ] {
            self.synthetic_click(Action::Tab(pane))?;
            require(
                self.views[0].scene.pane == pane,
                "settings navigation failed",
            )?;
        }
        self.synthetic_click(Action::Close)?;
        self.reveal(0, Pane::Controls, false);
        self.paint()?;
        require(
            self.views[0].layers_visible() == [true; 6],
            "controls input plane not live",
        )?;
        self.synthetic_click(Action::Volume(5))?;
        require(self.s.status.volume == Some(67), "slider increment failed")?;
        self.synthetic_click(Action::Edit)?;
        require(self.menu.is_some(), "popup failed")?;
        self.choice(Choice::Slot(0));
        self.choice(Choice::Assign(0, Tile::Power));
        require(
            self.s.tiles[0] == Tile::Power && self.s.tiles[2] == Tile::Network,
            "tile swap failed",
        )?;
        self.synthetic_click(Action::Edit)?;
        self.suppress(0, true);
        self.paint()?;
        require(
            self.views[0].layers_visible() == [false; 6]
                && self.menu.is_none()
                && self.views[0].scene.pane == Pane::None,
            "fullscreen left a native surface visible",
        )?;
        self.action(0, Action::Settings, POINT::default());
        require(
            self.views[0].scene.pane == Pane::None,
            "hidden panel reopened",
        )?;
        self.suppress(0, false);
        self.paint()?;
        require(
            self.views[0].layers_visible() == initial,
            "desktop preferences not restored",
        )?;
        self.cards(0, 0, true);
        require(self.cards.is_some(), "preview creation failed")?;
        self.suppress(0, true);
        require(self.cards.is_none(), "fullscreen left a preview visible")?;
        self.suppress(0, false);
        self.paint()?;
        self.action(0, Action::Toggle(Switch::AutoHide), POINT::default());
        self.pointer(POINT::default());
        self.paint()?;
        require(
            self.views[0].layers_visible() == [true, true, false, false, false, false],
            "auto-hide did not dismiss dock",
        )?;
        let b = self.views[0].area;
        let edge = POINT {
            x: b.left + 400,
            y: b.bottom - 1,
        };
        self.pointer(edge);
        self.stamp += 120;
        self.pointer(edge);
        self.paint()?;
        require(
            self.views[0].layers_visible() == initial,
            "edge dwell failed",
        )?;
        self.suppress(0, true);
        self.stamp += 150;
        self.pointer(edge);
        self.paint()?;
        require(
            self.views[0].layers_visible() == [false; 6],
            "fullscreen allowed edge reveal",
        )?;
        self.suppress(0, false);
        self.paint()?;
        require(
            self.views[0].layers_visible() == [true, true, false, false, false, false],
            "auto-hide preference was lost",
        )?;
        self.s.options.desktop = false;
        self.rebuild()?;
        let h = self.views[0].main();
        unsafe {
            SendMessageW(h, WM_KEYDOWN, VK_F3 as usize, 0);
        }
        self.receive()?;
        self.paint()?;
        require(
            self.views[0].scene.pane == Pane::Controls && self.views[0].drop_target.is_some(),
            "window mode switch failed",
        )?;
        unsafe {
            SendMessageW(h, WM_KEYDOWN, VK_ESCAPE as usize, 0);
        }
        self.receive()?;
        self.paint()?;
        require(
            self.views[0].scene.pane == Pane::None,
            "escape did not close panel",
        )?;
        Ok(
            json!({"passed":true,"version":env!("CARGO_PKG_VERSION"),"frames":self.frames,"compositionAvailable":self.comp.is_some(),
            "effectsEnabled":self.effects,"inputMasks":true,"mediaRemoved":true,"settings":true,"fullscreen":true,"autoHide":true,
            "startButton":true,"headerMenu":true,
            "oleDrop":true,"preview":true,"taskbarClaimed":self.lease.running()}),
        )
    }
}
pub fn smoke(report: Option<&Path>) -> ResultBox<()> {
    pump::register()?;
    let mut s = ui::sample::demo();
    s.options.desktop = true;
    s.options.animate = false;
    let mut c = Cove::new(s, PathBuf::new(), true, true, false)?;
    let result = c.exercise();
    if let Some(path) = report {
        match &result {
            Ok(r) => write(path, r.clone())?,
            Err(e) => write(path, json!({"passed":false,"error":e.to_string()}))?,
        }
    }
    result.map(|_| ())
}
mod measurement;
pub use measurement::measure;
fn p95(samples: &[f64]) -> Option<f64> {
    if samples.is_empty() {
        return None;
    }
    let mut v = samples.to_vec();
    v.sort_by(f64::total_cmp);
    Some(v[(v.len() * 95).div_ceil(100) - 1])
}
pub fn probe(mode: &str, seconds: u32, path: &Path) -> ResultBox<()> {
    pump::register()?;
    let live = mode == "live";
    let mut s = if live {
        Shared::new(Options::default())
    } else {
        ui::sample::demo()
    };
    s.options.desktop = false;
    s.options.animate = true;
    let mut app = Cove::new(s, config::home(), true, true, false)?;
    let area = app.views[0].area;
    let (w, h) = (area.w() as u32, area.h() as u32);
    let wall = image::system_path().and_then(|p| image::wallpaper(&p, w, h).ok());
    app.views[0].scene.fallback = wall.is_none();
    app.views[0].scene.wall = wall.unwrap_or_else(|| ui::sample::waves(w, h));
    app.views[0].scene.sample();
    app.mark(ALL);
    app.paint()?;
    if live {
        app.services = Some(Services::start(&app.bus, &app.dir, false));
        app.hooks = Some(events::Hooks::new(app.owner.0));
    }
    let mut costs = Vec::new();
    let mut intervals = Vec::new();
    let mut opened = Vec::new();
    let mut previous = None;
    let mut toggle = 430.;
    let mut ticks = 0;
    let mut shell_updates = 0;
    let start = Instant::now();
    let mut frame = 0.;
    loop {
        let t = start.elapsed().as_secs_f64() * 1000.;
        if t >= seconds as f64 * 1000. {
            break;
        }
        app.stamp = now();
        let mut opening = false;
        if mode == "popup" && t >= toggle {
            toggle += 430.;
            let view = &mut app.views[0];
            opening = view.scene.pane == Pane::None;
            view.scene.show(Pane::Appearance, &app.s, true);
            previous = None;
        }
        let animation = mode == "sweep" || app.views[0].scene.reveal.moving();
        if animation && t >= frame {
            let tick = Instant::now();
            if let Some(prev) = previous {
                intervals.push(t - prev)
            }
            previous = Some(t);
            if mode == "sweep" {
                let v = &mut app.views[0];
                let d = v.scene.dock;
                let p = Point {
                    x: d.width / 2.
                        + 270. * d.density * (t as f32 * std::f32::consts::PI / 1000.).sin(),
                    y: d.plate().mid().y,
                };
                v.scene.dock.track(p, true);
                v.scene.pointer = p;
                v.dirty = BODY;
            }
            app.frame()?;
            ticks += 1;
            let cost = tick.elapsed().as_secs_f64() * 1000.;
            costs.push(cost);
            if opening {
                opened.push(cost)
            }
            frame = (frame + 1000. / 60.).max(t + 1.);
        } else if live {
            while let Ok(n) = app.rx.try_recv() {
                if matches!(n, Notice::Feed(_)) {
                    shell_updates += 1
                }
                app.notice(n);
            }
            app.receive()?;
            app.tick()?;
        }
        let elapsed = start.elapsed().as_secs_f64() * 1000.;
        let delay = if animation {
            (frame - elapsed).clamp(0., 17.)
        } else if mode == "popup" {
            (toggle - elapsed).clamp(0., 430.)
        } else {
            250.
        };
        pump::idle(!animation);
        pump::wait_precise(&[], delay.min(seconds as f64 * 1000. - elapsed).max(0.))?;
        if !live {
            pump::clear()
        }
    }
    let elapsed = start.elapsed().as_secs_f64();
    let scene = &app.views[0].scene;
    write(
        path,
        json!({
            "Mode":mode,"Seconds":elapsed,"Width":w,"Height":h,"Scale":scene.scale,"Fallback":scene.fallback,"Frames":app.frames,
            "Pins":app.s.apps.iter().filter(|a|a.pinned()).count(),"Windows":app.s.apps.iter().map(|a|a.windows.len()).sum::<usize>(),
            "Groups":app.s.apps.len(),"ResolvedIcons":app.s.icons.len(),"AudioAvailable":app.s.status.volume.is_some(),
            "ShellUpdates":shell_updates,"Ticks":ticks,"IdleEcoAccepted":pump::idle(false),"FrameIntervalP95Ms":p95(&intervals),
            "OpenCount":opened.len(),"FirstOpenMs":opened.first(),"OpenP95Ms":p95(&opened),"DrawP95Ms":p95(&costs),
            "LongIntervals":intervals.iter().filter(|&&t|t>16.67).count(),"Intervals":intervals.len(),"AnimationHz":ticks as f64/elapsed
        }),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        process::{Command, Stdio},
        time::Duration,
    };
    use windows_sys::Win32::System::Threading::{
        CreateEventW, EVENT_MODIFY_STATE, OpenEventW, SetEvent, WaitForSingleObject,
    };

    #[test]
    #[ignore = "opens the real Windows Start menu in the current desktop session"]
    fn native_start_menu_from_dock() {
        let _ole = files::Ole::new().unwrap();
        let _com = Apartment::init(true).unwrap();
        pump::register().unwrap();
        let mut s = ui::sample::demo();
        s.options.desktop = true;
        s.options.animate = false;
        let mut c = Cove::new(s, PathBuf::new(), true, true, false).unwrap();
        let scene = &c.views[0].scene;
        let center = scene.dock.tile(0).mid();
        let cmd = scene.hit(center, &c.s);
        assert_eq!(cmd, Action::StartMenu);
        use windows::Win32::{
            System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance},
            UI::Shell::{AppVisibility, IAppVisibility},
        };
        let app: IAppVisibility =
            unsafe { CoCreateInstance(&AppVisibility, None, CLSCTX_INPROC_SERVER) }.unwrap();
        let launcher = || unsafe { app.IsLauncherVisible() }.unwrap().as_bool();
        assert!(
            !launcher(),
            "close the existing Start menu before this test"
        );
        // The shell can give SearchHost the focus while Start is open.
        // Check the launcher's actual visibility, not the foreground process.
        let toggle = |c: &mut Cove, expected: bool| {
            assert!(!c.views[0].scene.blocked);
            let p = c.at(0, center);
            c.smoke = false;
            c.action(0, cmd, p);
            c.smoke = true;
            let start = Instant::now();
            while start.elapsed() < Duration::from_secs(4) {
                pump::wait(&[], 20).unwrap();
                c.receive().unwrap();
                if launcher() == expected && start.elapsed() >= Duration::from_millis(320) {
                    assert!(c.empty());
                    return;
                }
            }
            panic!("Windows launcher visibility did not become {expected}");
        };
        toggle(&mut c, true);
        toggle(&mut c, false);
    }

    // A separate process is necessary: production correctly excludes its own
    // HWNDs. This fixture cannot activate, move the cursor or appear in Alt+Tab.
    #[test]
    fn borderless_player_fixture() {
        let Some(name) = std::env::var_os("COVE_TEST_PLAYER_EVENT") else {
            return;
        };
        unsafe {
            SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            let ready =
                Handle::new(OpenEventW(EVENT_MODIFY_STATE, 0, wide(name).as_ptr())).unwrap();
            let bounds = Bounds::new(-29800, -29800, 1200, 760);
            assert!(
                Screen::list(true)
                    .iter()
                    .all(|s| !s.bounds.overlaps(bounds))
            );
            let w = Native::create(
                "STATIC",
                "Cove test frame",
                WS_POPUP,
                WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                bounds,
                null_mut(),
            )
            .unwrap();
            assert_ne!(
                SetWindowPos(
                    w.0,
                    HWND_TOP,
                    bounds.left,
                    bounds.top,
                    bounds.w(),
                    bounds.h(),
                    SWP_SHOWWINDOW | SWP_NOACTIVATE
                ),
                0
            );
            SetEvent(ready.0);
            let until = Instant::now() + Duration::from_secs(12);
            while Instant::now() < until {
                let mut m = MSG::default();
                while PeekMessageW(&mut m, null_mut(), 0, 0, PM_REMOVE) != 0 {
                    DispatchMessageW(&m);
                }
                if IsWindow(w.0) == 0 {
                    break;
                }
                thread::sleep(Duration::from_millis(12));
            }
        }
    }
    fn observe_fullscreen(c: &mut Cove, expected: &[bool]) {
        let start = Instant::now();
        while start.elapsed() < Duration::from_secs(3) {
            pump::wait(&[], 10).unwrap();
            c.stamp = now();
            c.receive().unwrap();
            c.tick().unwrap();
            if c.views
                .iter()
                .map(|v| v.scene.blocked)
                .eq(expected.iter().copied())
            {
                // Disable the periodic fallback for the next transition to
                // prove it came from a real WinEvent or shell notification.
                c.due.visibility = NEVER;
                return;
            }
        }
        panic!("No fullscreen transition to {expected:?} from native window events");
    }
    #[test]
    fn detects_another_process_fullscreen_and_restores_only_that_display() {
        unsafe {
            SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        let _ole = files::Ole::new().unwrap();
        let _com = Apartment::init(true).unwrap();
        pump::register().unwrap();
        let mut s = ui::sample::demo();
        s.options.desktop = true;
        s.options.animate = false;
        let mut c = Cove::new(s, PathBuf::new(), true, true, false).unwrap();
        let mut other = c.views[0].screen.clone();
        other.bounds.left += 1200;
        other.bounds.right += 1200;
        other.work = other.bounds;
        other.primary = false;
        c.views
            .push(View::desktop(other, &c.s, None, true).unwrap());
        c.reveal(0, Pane::Controls, false);
        c.paint().unwrap();
        assert_eq!(c.views[0].layers_visible(), [true; 6]);
        let right = c.views[1].layers_visible();
        c.hooks = Some(events::Hooks::new(c.owner.0));
        c.due.visibility = NEVER;
        let name = format!(r"Local\Cove.Test.{}.{}", std::process::id(), now());
        let signal =
            Handle::new(unsafe { CreateEventW(null(), 0, 0, wide(&name).as_ptr()) }).unwrap();
        let mut child = Command::new(std::env::current_exe().unwrap())
            .args([
                "--exact",
                "host::diagnostics::tests::borderless_player_fixture",
            ])
            .env("COVE_TEST_PLAYER_EVENT", name)
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .spawn()
            .unwrap();
        assert_eq!(
            unsafe { WaitForSingleObject(signal.0, 5000) },
            WAIT_OBJECT_0
        );
        let h = all_windows()
            .into_iter()
            .find(|&h| pid(h) == child.id() && class(h) == "Static")
            .or_else(|| {
                all_windows()
                    .into_iter()
                    .find(|&h| pid(h) == child.id() && class(h).eq_ignore_ascii_case("static"))
            })
            .unwrap();
        observe_fullscreen(&mut c, &[true, false]);
        let during = c.views[0].layers_visible();
        let untouched = c.views[1].layers_visible();
        // Shrink the player, move full screen to the other display, then span
        // both monitors. Only the child owns this off-screen fixture HWND.
        let resize = |left: i32, width: i32| {
            let area = Bounds::new(left, -29800, width, 760);
            assert!(Screen::list(true).iter().all(|s| !s.bounds.overlaps(area)));
            assert_ne!(
                unsafe {
                    SetWindowPos(
                        h,
                        null_mut(),
                        left,
                        -29800,
                        width,
                        760,
                        SWP_NOACTIVATE | SWP_NOZORDER | SWP_ASYNCWINDOWPOS,
                    )
                },
                0
            );
        };
        resize(-29800, 1180);
        observe_fullscreen(&mut c, &[false, false]);
        resize(-28600, 1200);
        observe_fullscreen(&mut c, &[false, true]);
        assert_eq!(c.views[1].layers_visible(), [false; 6]);
        resize(-29800, 2400);
        observe_fullscreen(&mut c, &[true, true]);
        assert!(c.views.iter().all(|v| v.layers_visible() == [false; 6]));
        unsafe {
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
        assert!(child.wait().unwrap().success());
        assert_eq!(during, [false; 6]);
        assert_eq!(untouched, right);
        observe_fullscreen(&mut c, &[false, false]);
        assert_eq!(
            c.views[0].layers_visible(),
            [true, true, true, true, false, false]
        );
        assert_eq!(c.views[1].layers_visible(), right);
    }
}
