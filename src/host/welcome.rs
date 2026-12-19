use super::*;
const CHOICES: [Rect; 2] = [rect(31., 347., 225., 52.), rect(264., 347., 225., 52.)];
fn paint(c: &mut Canvas, s: &Shared, focus: usize, hot: Option<usize>) -> WinResult<()> {
    c.begin(Point::default());
    c.fill(rect(0., 0., 522., 426.), 0., WHITE);
    let sky = rect(0., 0., 521., 164.);
    c.gradient(
        sky,
        0.,
        (0., 5.),
        (514., 146.),
        &[(0., 0xff1844a5), (0.5, 0xff456be2), (1., 0xff8e6cf3)],
    );
    c.push_clip(sky);
    for (a, b, d, e, ink) in [
        (65., 195., 15., 57., 0x6e9bcdff),
        (40., 92., 235., 77., 0x873ebfff),
        (121., 215., 47., 110., 0x64262ab2),
    ] {
        let mut pts = Vec::new();
        for i in 0..=100 {
            let t = i as f32 / 100.;
            let u = 1. - t;
            pts.push((
                520. * t,
                u * u * u * a + 3. * u * u * t * b + 3. * t * t * u * d + t * t * t * e,
            ));
        }
        pts.extend([(520., 164.), (0., 164.)]);
        c.polygon(&pts, ink);
    }
    c.polygon(
        &[
            (225., 22.),
            (224., 31.),
            (220., 38.),
            (209., 46.),
            (225., 46.),
        ],
        WHITE,
    );
    c.polygon(&[(228., 29.), (228., 46.), (240., 46.)], WHITE);
    c.polygon(&[(207., 49.), (243., 49.), (235., 55.), (215., 55.)], WHITE);
    c.bold("Cove", rect(248., 13., 110., 49.), 32., WHITE);
    let r = rect(68., 82., 384., 61.);
    c.fill(r.offset(0., 6.), 28., 0x2021316a);
    c.vertical(r, 28., 0x99ffffff, 0x5575a4ff);
    c.border(r, 28., 1.4, 0xb0ffffff);
    for x in [131., 390.] {
        c.line(x, 99., x, 126., 1., 0x5525316d)
    }
    ui::bars::windows_logo(c, rect(82., 93., 38., 38.));
    for (i, app) in s.apps.iter().take(4).enumerate() {
        ui::bars::app_art(c, s, app, rect(143. + 48. * i as f32, 93., 38., 38.));
    }
    ui::bars::settings(c, rect(335., 79., 48., 48.));
    if let Some(icon) = &s.bins[0] {
        c.image(icon, rect(401., 93., 38., 38.), 1.)
    }
    for x in [162., 306.] {
        c.dot(x, 135., 2., INK)
    }
    c.fill(rect(335., 48., 48., 24.), 9., INK);
    c.center("设置", rect(335., 48., 48., 24.), 12., WHITE);
    c.pop_clip();
    c.bold(
        "在桌面上显示程序坞和顶栏",
        rect(34., 184., 452., 36.),
        23.,
        INK,
    );
    c.label(
        "默认保留当前壁纸和 Windows 任务栏。",
        rect(34., 222., 452., 25.),
        15.,
        0xff4b5975,
    );
    c.label(
        "鼠标悬停可放大图标。点击右起第二个图标打开设置。",
        rect(64., 263., 432., 26.),
        14.,
        INK,
    );
    c.label(
        "右键点击设置图标，可退出 Cove 或恢复隐藏的任务栏。",
        rect(64., 299., 432., 26.),
        14.,
        INK,
    );
    c.symbol('\u{e7c9}', 44., 276., 17., BLUE);
    c.symbol('\u{e7a7}', 44., 312., 17., BLUE);
    for (i, &b) in CHOICES.iter().enumerate() {
        c.fill(
            b,
            12.,
            match (i == 1, hot == Some(i)) {
                (true, true) => 0xff154bbc,
                (true, false) => 0xff1f58de,
                (false, true) => 0xffe0ebff,
                _ => 0xffedf2fe,
            },
        );
        c.text(
            ["先在窗口试用", "启用桌面"][i],
            b,
            16.,
            Face::Bold,
            Align::Center,
            if i == 1 { WHITE } else { BLUE },
        );
        if i == focus {
            c.border(b.inset(3.), 9., 1.3, if i == 1 { 0xaaffffff } else { BLUE })
        }
    }
    c.end()
}
pub fn render(path: &Path) -> Result<(), Box<dyn std::error::Error>> {
    let mut c = Canvas::new(780, 636, 1.5)?;
    paint(&mut c, &ui::sample::demo(), 1, None)?;
    c.png(path)?;
    Ok(())
}
pub fn ask() -> WinResult<Option<bool>> {
    let Some(screen) = Screen::list(false).into_iter().next() else {
        return Ok(None);
    };
    let b = screen.work;
    let k = screen
        .scale
        .min((b.w() - 32) as f32 / 520.)
        .min((b.h() - 90) as f32 / 424.)
        .max(0.3);
    let style = WS_CAPTION | WS_SYSMENU;
    let mut r = RECT {
        right: (520. * k).round() as i32,
        bottom: (424. * k).round() as i32,
        ..Default::default()
    };
    unsafe {
        AdjustWindowRectExForDpi(
            &mut r,
            style,
            0,
            WS_EX_APPWINDOW,
            (screen.scale * 96.) as u32,
        );
    }
    let w = r.right - r.left;
    let h = r.bottom - r.top;
    let win = Native::create(
        CLASS,
        "欢迎使用 Cove",
        style,
        WS_EX_APPWINDOW,
        Bounds::new(b.left + (b.w() - w) / 2, b.top + (b.h() - h) / 2, w, h),
        null_mut(),
    )?;
    let s = ui::sample::demo();
    let mut buffer = None;
    let mut focus = 1;
    let mut down = None;
    let mut hot = None;
    let mut dirty = true;
    unsafe {
        ShowWindow(win.0, SW_SHOWNORMAL);
        SetForegroundWindow(win.0);
    }
    loop {
        let Some(area) = client(win.0) else {
            return Ok(None);
        };
        let k = area.w() as f32 / 520.;
        if dirty {
            let c = canvas(&mut buffer, area, k)?;
            paint(c, &s, focus, hot)?;
            unsafe {
                let dc = GetDC(win.0);
                c.blit(dc);
                ReleaseDC(win.0, dc);
            }
            dirty = false;
        }
        pump::wait(&[], u32::MAX)?;
        while let Some(event) = pump::pop() {
            if matches!(event, pump::Input::Quit) {
                return Ok(None);
            }
            let pump::Input::Window(m) = event else {
                continue;
            };
            if m.h != win.0 {
                continue;
            }
            match m.msg {
                WM_CLOSE => return Ok(None),
                WM_PAINT | WM_SIZE | WM_DPICHANGED => dirty = true,
                WM_KEYDOWN => match m.w as u16 {
                    VK_ESCAPE => return Ok(None),
                    VK_RETURN | VK_SPACE => return Ok(Some(focus == 1)),
                    VK_LEFT | VK_RIGHT | VK_TAB => {
                        focus = 1 - focus;
                        dirty = true
                    }
                    _ => (),
                },
                WM_LBUTTONDOWN | WM_LBUTTONUP | WM_MOUSEMOVE => {
                    let hit = CHOICES.iter().position(|r| r.contains(local(area, k, m.p)));
                    if hit != hot {
                        hot = hit;
                        dirty = true
                    }
                    if m.msg == WM_LBUTTONDOWN {
                        down = hit;
                        if let Some(i) = hit {
                            focus = i;
                            dirty = true
                        }
                    }
                    if m.msg == WM_LBUTTONUP && down.take() == hit && hit.is_some() {
                        return Ok(Some(hit == Some(1)));
                    }
                }
                _ => (),
            }
        }
    }
}
