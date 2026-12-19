//! Reproducible timing of the production materials and header. No HWND capture,
//! access to other applications or dependence on the user's media state.
use super::*;
use serde_json::Value;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, GetProcessTimes};

fn timing(mut values: Vec<f64>) -> Value {
    values.sort_by(f64::total_cmp);
    let n = values.len();
    json!({"MedianMs":(values[(n-1)/2]+values[n/2])*0.5,"P95Ms":p95(&values)})
}
fn cpu() -> Option<f64> {
    let [mut creation, mut exit, mut kernel, mut user] = [FILETIME::default(); 4];
    let ticks = |t: FILETIME| (t.dwHighDateTime as u64) << 32 | t.dwLowDateTime as u64;
    let ok = unsafe {
        GetProcessTimes(
            GetCurrentProcess(),
            &mut creation,
            &mut exit,
            &mut kernel,
            &mut user,
        )
    };
    (ok != 0).then(|| (ticks(kernel) + ticks(user)) as f64 * 0.0001)
}
fn ms(start: Instant) -> f64 {
    start.elapsed().as_secs_f64() * 1000.
}
fn media() -> ResultBox<Value> {
    let mut s = ui::sample::demo();
    s.options.desktop = true;
    s.track = Some(ui::sample::music());
    let mut screens = Vec::new();
    for _ in 0..2 {
        let scene = Scene::new(2560, 1440, 1.25, Image::new(1, 1, vec![240; 4]), &s);
        let c = Canvas::new(2560, 45, scene.scale)?;
        screens.push((scene, c));
    }
    let mut values = Vec::new();
    for i in -100..500 {
        s.track.as_mut().unwrap().playing = i % 2 == 0;
        let start = Instant::now();
        for (view, canvas) in &mut screens {
            canvas.begin(Point::default());
            view.draw(canvas, &s, Layer::Header, false);
            canvas.end()?;
        }
        if i >= 0 {
            values.push(ms(start))
        }
    }
    let mut result = timing(values);
    result["Screens"] = json!(screens.len());
    result["Samples"] = json!(500);
    Ok(result)
}
fn glass_profile(width: u32, height: u32, k: f32) -> ResultBox<Value> {
    let mut s = ui::sample::demo();
    s.options.animate = false;
    let mut view = Scene::new(
        width as i32,
        height as i32,
        k,
        ui::sample::waves(width, height),
        &s,
    );
    view.show(Pane::Controls, &s, false);
    let area = view.panel_rect(&s);
    let panel = glass::Recipe::new(
        k,
        area,
        glass::Kind::Panel,
        Finish::Liquid,
        Some(&view.wall),
        false,
    );
    let dock = glass::Recipe::new(
        k,
        rect(
            (view.dock.width - 888.) * 0.5,
            view.dock.height - 82.,
            888.,
            76.,
        ),
        glass::Kind::Dock,
        Finish::Liquid,
        Some(&view.wall),
        false,
    );
    let (mut panel_cost, mut dock_cost, mut both) = (vec![], vec![], vec![]);
    let mut initial = None;
    for i in -8..12 {
        if i == 0 {
            initial = cpu()
        }
        let start = Instant::now();
        let a = std::hint::black_box(panel.texture());
        let first = ms(start);
        let b = std::hint::black_box(dock.texture());
        let total = ms(start);
        if i >= 0 {
            panel_cost.push(first);
            dock_cost.push(total - first);
            both.push(total);
        }
        drop((a, b));
    }
    let cpu_cost = initial.zip(cpu()).map(|(a, b)| b - a);
    let mut canvas = Canvas::new(
        (area.w * k).ceil() as i32 + 96,
        (area.h * k).ceil() as i32 + 96,
        k,
    )?;
    let (mut cold, mut cached) = (vec![], vec![]);
    for i in -3..12 {
        view.glass = glass::Glass::default();
        for list in [&mut cold, &mut cached] {
            let start = Instant::now();
            canvas.begin(Point {
                x: area.x - 22.,
                y: area.y - 22.,
            });
            view.draw(&canvas, &s, Layer::Panel, false);
            canvas.end()?;
            if i >= 0 {
                list.push(ms(start));
            }
        }
    }
    Ok(json!({
        "Width":width,"Height":height,"Scale":k,"PanelDip":[area.w,area.h],"Panel":timing(panel_cost),
        "Dock":timing(dock_cost),"Pair":timing(both),"ProcessCpuTotalMs":cpu_cost,
        "ProcessCpuMsPerPair":cpu_cost.map(|n|n/12.),"Controls":{"Cold":timing(cold),"Cached":timing(cached)}
    }))
}
pub fn measure(kind: &str, path: &Path) -> ResultBox<()> {
    let mut report = if kind == "media" {
        media()?
    } else {
        json!({"Rounds":12,"WarmupRounds":8,"Finish":0,"DockDip":[888,76],
            "Profiles":[glass_profile(1440,810,1.25)?,glass_profile(2160,1215,1.875)?]})
    };
    report["Version"] = json!(env!("CARGO_PKG_VERSION"));
    write(path, report)
}
