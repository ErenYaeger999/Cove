//! Deterministic artwork for fallback, visual tests and shareable previews.
//! No current wallpaper, installed application list or media history is needed.
use super::*;
use crate::apps::{Link, Window};
use std::path::Path;

pub fn waves(w: u32, h: u32) -> Image {
    let mut pixels = vec![255; (w * h * 4) as usize];
    let blend = |a: [f32; 3], b: [f32; 3], f: f32| {
        std::array::from_fn::<_, 3, _>(|i| a[i] + (b[i] - a[i]) * f.clamp(0., 1.))
    };
    for x in 0..w {
        let u = x as f32 / w as f32;
        let curves = [
            (
                0.24 + 0.10 * (6.8 * u + 1.4).cos() + 0.15 * (u - 0.46).abs(),
                [237., 241., 255.],
                [107., 188., 254.],
                [186., 138., 252.],
            ),
            (
                0.49 + 0.22 * (5.2 * u - 1.10).sin(),
                [190., 239., 255.],
                [63., 165., 244.],
                [63., 59., 220.],
            ),
            (
                0.79 - 0.24 * (4.2 * u - 2.0).sin(),
                [176., 223., 255.],
                [42., 100., 216.],
                [164., 100., 225.],
            ),
            (
                0.83 + 0.18 * (6.2 * u - 2.3).cos(),
                [180., 239., 255.],
                [65., 93., 205.],
                [91., 58., 188.],
            ),
            (
                1.04 - 0.20 * (5.4 * u - 1.9).sin(),
                [151., 195., 253.],
                [48., 75., 199.],
                [69., 54., 154.],
            ),
        ];
        let sky = blend([164., 222., 255.], [211., 179., 255.], u);
        for y in 0..h {
            let v = y as f32 / h as f32;
            let mut color = blend(
                sky,
                [255., 247., 253.],
                (1. - ((u - 0.26) * 2.1).powi(2) - (v - 0.2).abs() * 3.1).max(0.) * 0.79,
            );
            for (i, (wave, tip, a, b)) in curves.iter().enumerate() {
                let d = v - wave;
                if d < -0.045 {
                    continue;
                }
                if d < 0. {
                    color = blend(color, [32., 34., 123.], 0.17 * (d * 79.).exp());
                    continue;
                }
                let k = if i == 0 { 0.70 } else { 0.48 };
                let mut layer = blend(*a, *b, u);
                layer = blend(layer, *tip, k * (-d * 9.).exp());
                layer = blend(layer, [255., 254., 255.], 0.64 * (-d * 580.).exp());
                color = blend(color, layer, (d * h as f32) + 0.62);
            }
            let at = ((y * w + x) * 4) as usize;
            for j in 0..3 {
                pixels[at + j] = color[2 - j].round() as u8
            }
        }
    }
    Image::new(w, h, pixels)
}
pub fn demo() -> Shared {
    let mut s = Shared::new(Options::default());
    s.options.desktop = false;
    s.status = Status {
        input: "中".into(),
        battery: Some(84),
        charging: true,
        volume: Some(62),
        muted: false,
        connected: true,
        wireless: true,
        output: "立体声耳机".into(),
        bluetooth: Some(true),
        device: "耳机已连接".into(),
    };
    s.date = Date {
        year: 2026,
        month: 6,
        day: 12,
        weekday: 5,
        hour: 10,
        minute: 24,
    };
    for (i, name) in ["文件资源管理器", "浏览器", "照片", "音乐", "终端", "日历"]
        .into_iter()
        .enumerate()
    {
        let a = App {
            key: name.into(),
            id: crate::apps::hash(name),
            name: name.into(),
            pin: Some(Link {
                name: name.into(),
                ..Default::default()
            }),
            windows: if matches!(i, 0 | 1 | 3) {
                vec![Window {
                    active: i == 3,
                    ..Default::default()
                }]
            } else {
                vec![]
            },
            ..Default::default()
        };
        if let Some(icon) = art::illustration(i) {
            s.icons.insert(a.key.clone(), icon);
        }
        s.apps.push(a);
    }
    s
}
pub fn music() -> Track {
    Track {
        title: "落日航线".into(),
        artist: "海岸电台".into(),
        playing: true,
        previous: true,
        toggle: true,
        next: true,
        in_header: true,
        revision: 1,
    }
}
pub fn render(
    dir: &Path,
    mut s: Shared,
    wall: Image,
    k: f32,
    example: bool,
) -> Result<(), Box<dyn std::error::Error>> {
    std::fs::create_dir_all(dir)?;
    let (w, h) = (wall.width as i32, wall.height as i32);
    let mut view = Scene::new(w, h, k, wall, &s);
    view.brightness = Some(78);
    let mut c = Canvas::new(w, h, k)?;
    for (i, (name, pane)) in [
        ("desktop", Pane::None),
        ("hover", Pane::None),
        ("controls", Pane::Controls),
        ("appearance", Pane::Appearance),
        ("desktop-settings", Pane::Desktop),
        ("gestures", Pane::Gestures),
        ("updates", Pane::Updates),
        ("wallpaper", Pane::Wallpaper),
        ("calendar", Pane::Calendar),
        ("about", Pane::About),
        ("settings", Pane::None),
        ("frost", Pane::Controls),
        ("solid", Pane::Controls),
        ("no-media", Pane::Controls),
        ("power-menu", Pane::None),
        ("start", Pane::None),
    ]
    .into_iter()
    .enumerate()
    {
        if example {
            s.bin_full = i > 0 && i != 13;
            s.track = if i > 0 && i != 13 {
                Some(music())
            } else {
                None
            };
        }
        s.options.material = match name {
            "frost" => 1,
            "solid" => 2,
            _ => 0,
        };
        view.show(pane, &s, false);
        view.dock.leave();
        view.pointer = Point::OUT;
        if matches!(name, "start" | "hover" | "controls" | "settings") {
            let index = match name {
                "start" => 0,
                "settings" => view.dock.settings(),
                _ => view.dock.count / 2,
            };
            let p = Point {
                x: view.dock.center(index),
                y: view.dock.plate().y + 20.,
            };
            view.pointer = p;
            view.dock.track(p, true);
        }
        view.selected = Action::Status(Tile::Network);
        view.advance(1., &s.options);
        c.begin(Point::default());
        view.draw(&c, &s, Layer::Preview, false);
        if name == "power-menu" {
            crate::host::render_header_menu(&c)
        }
        c.end()?;
        c.png(&dir.join(format!("{name}.png")))?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn check_narrow_header_with_three_tray_pins_and_long_song() {
        let _com = crate::os::Apartment::init(true).unwrap();
        let mut s = demo();
        s.tray_enabled = true;
        for (n, icon) in s.icons.values().take(3).enumerate() {
            s.tray.push(TrayItem {
                key: n.to_string(),
                icon: icon.clone(),
                pinned: true,
                label: "应用".into(),
                tooltip: String::new(),
            });
        }
        s.track = Some(Track {
            title: "非常长的歌曲名".repeat(25),
            ..music()
        });
        for (width, height, dpi) in [
            (808, 608, 1.),
            (1280, 720, 1.25),
            (1920, 1080, 1.5),
            (2560, 1440, 2.),
        ] {
            let mut v = Scene::new(width, height, dpi, Image::new(1, 1, vec![255; 4]), &s);
            let mut c = Canvas::new(width, (v.scale * 35.).ceil() as i32, v.scale).unwrap();
            c.begin(Point::default());
            v.draw(&c, &s, Layer::Header, false);
            c.end().unwrap();
            let mut hits = v.header_hits.clone();
            hits.sort_by(|a, b| a.0.x.total_cmp(&b.0.x));
            assert!(
                hits.windows(2)
                    .all(|pair| pair[0].0.right() <= pair[1].0.x + 0.001)
            );
            assert_eq!(
                hits.iter()
                    .filter(|(_, a)| matches!(a, Action::Tray(_)))
                    .count(),
                3
            );
            assert!(hits.iter().any(|(_, a)| *a == Action::Media));
            for (r, a) in hits {
                assert!(r.x >= 0. && r.right() <= v.dock.width && r.w > 0.);
                assert_eq!(v.hit(r.mid(), &s), a);
                v.pass_header = true;
                assert_eq!(v.hit(r.mid(), &s), Action::None);
                v.pass_header = false;
            }
        }
    }
    #[test]
    fn all_overflow_entries_are_accessible_once_and_last_page_drops_stale_hits() {
        let _com = crate::os::Apartment::init(true).unwrap();
        let mut s = demo();
        s.options.animate = false;
        let base = s.apps.clone();
        s.apps = base.into_iter().cycle().take(39).collect();
        s.tray = (0..19)
            .map(|n| TrayItem {
                key: n.to_string(),
                icon: s.icons.values().next().unwrap().clone(),
                pinned: n < 3,
                label: "程序".into(),
                tooltip: String::new(),
            })
            .collect();
        let mut v = Scene::new(808, 608, 1., Image::new(1, 1, vec![255; 4]), &s);
        let mut c = Canvas::new(808, 608, 1.).unwrap();
        for pane in [Pane::More, Pane::Tray] {
            v.show(pane, &s, false);
            let start = if pane == Pane::More {
                v.visible_apps(&s)
            } else {
                0
            };
            let end = if pane == Pane::More {
                s.apps.len()
            } else {
                s.tray.len()
            };
            let mut seen = Vec::new();
            let pages = v.pages(&s);
            assert!(pages > 1);
            for page in 0..pages {
                v.page = page;
                c.begin(Point::default());
                v.draw(&c, &s, Layer::Panel, false);
                c.end().unwrap();
                let hits = &v.panel_hits;
                assert_eq!(
                    hits.iter().any(|(_, a)| *a == Action::Page(1)),
                    page + 1 < pages
                );
                assert_eq!(hits.iter().any(|(_, a)| *a == Action::Page(-1)), page > 0);
                for &(r, a) in hits {
                    assert_eq!(v.hit(r.mid(), &s), a);
                    if let Action::Tray(i) | Action::App(i) = a {
                        seen.push(i)
                    }
                }
            }
            assert_eq!(seen, (start..end).collect::<Vec<_>>());
        }
    }
    #[test]
    fn hide_removes_header_hits_preserves_preferences() {
        let _com = crate::os::Apartment::init(true).unwrap();
        let mut s = demo();
        let mut view = Scene::new(900, 640, 1., waves(900, 640), &s);
        let mut c = Canvas::new(900, 35, 1.).unwrap();
        let paint = |v: &mut Scene, c: &mut Canvas, s: &Shared| {
            c.begin(Point::default());
            v.draw(c, s, Layer::Header, false);
            c.end().unwrap();
        };
        s.track = Some(music());
        paint(&mut view, &mut c, &s);
        let p = view
            .header_hits
            .iter()
            .find(|(_, a)| *a == Action::Media)
            .unwrap()
            .0
            .mid();
        assert_eq!(view.hit(p, &s), Action::Media);
        s.track = None;
        paint(&mut view, &mut c, &s);
        assert_eq!(view.hit(p, &s), Action::None);
        assert!(
            !view
                .header_hits
                .iter()
                .any(|(_, a)| matches!(a, Action::Transport(_)))
        );
        view.show(Pane::Controls, &s, false);
        view.suppress(true, &s.options);
        paint(&mut view, &mut c, &s);
        assert!(c.pixels().iter().all(|b| *b == 0) && view.header_hits.is_empty());
        assert!(s.options.menu_bar && view.dock.reveal.value == 0. && view.pane == Pane::None);
        view.suppress(false, &s.options);
        paint(&mut view, &mut c, &s);
        assert!(!view.header_hits.is_empty() && view.dock.reveal.value == 1.);
    }
}
