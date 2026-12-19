//! Shared, version-tolerant storage for both the installed and portable builds.
use serde::{Deserialize, Serialize, de::DeserializeOwned};
use serde_json::Value;
use std::{
    collections::{BTreeMap, HashSet},
    fs,
    io::{self, Read, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicU64, Ordering},
};

pub const OPTIONS_LIMIT: usize = 65535;
pub const LIST_LIMIT: usize = 256 * 1024;

pub fn home() -> PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .unwrap_or_else(std::env::temp_dir);
    base.join("Cove")
}

pub fn read<T: DeserializeOwned>(path: &Path, max: usize) -> io::Result<T> {
    let mut buf = Vec::new();
    fs::File::open(path)?
        .take((max + 1) as u64)
        .read_to_end(&mut buf)?;
    if buf.len() > max {
        return Err(io::ErrorKind::InvalidData.into());
    }
    serde_json::from_slice(buf.strip_prefix(b"\xef\xbb\xbf").unwrap_or(&buf))
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))
}

// A crash can leave a temp file. It can never expose a half-written configuration.
pub fn save(path: &Path, data: &impl Serialize, max: usize) -> io::Result<()> {
    static SEQ: AtomicU64 = AtomicU64::new(0);
    let bytes = serde_json::to_vec(data)?;
    if bytes.len() > max {
        return Err(io::ErrorKind::InvalidData.into());
    }
    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir)?;
    }
    let tmp = path.with_extension(format!(
        "{}.{}.{}.tmp",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default()
            .as_nanos(),
        SEQ.fetch_add(1, Ordering::Relaxed)
    ));
    let mut file = fs::File::create_new(&tmp)?;
    let r = file.write_all(&bytes).and_then(|_| file.sync_all());
    drop(file);
    let r = r.and_then(|_| fs::rename(&tmp, path));
    if r.is_err() {
        let _ = fs::remove_file(tmp);
    }
    r
}

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(default, rename_all = "PascalCase")]
pub struct Options {
    pub desktop: bool,
    pub dock_auto_hide: bool,
    pub all_screens: bool,
    pub hide_taskbar: bool,
    pub start_on_login: bool,
    pub auto_check_updates: bool,
    pub click_to_show_desktop: bool,
    pub task_view_hot_corner: bool,
    pub material: i32,
    pub size_mode: i32,
    pub zoom: bool,
    pub animate: bool,
    pub menu_bar: bool,
    pub wallpaper_path: Option<PathBuf>,
    #[serde(flatten)]
    extra: BTreeMap<String, Value>,
}
impl Default for Options {
    fn default() -> Self {
        Self {
            desktop: true,
            dock_auto_hide: false,
            all_screens: true,
            hide_taskbar: false,
            start_on_login: false,
            auto_check_updates: false,
            click_to_show_desktop: false,
            task_view_hot_corner: false,
            material: 0,
            size_mode: 1,
            zoom: true,
            animate: true,
            menu_bar: true,
            wallpaper_path: None,
            extra: BTreeMap::new(),
        }
    }
}
impl Options {
    pub fn load(dir: &Path) -> Self {
        let mut opt: Self = read(&dir.join("desktop.json"), OPTIONS_LIMIT).unwrap_or_default();
        if !(0..=2).contains(&opt.material) {
            opt.material = 0
        }
        opt.size_mode = opt.size_mode.clamp(0, 2);
        opt.wallpaper_path = opt.wallpaper_path.filter(|p| p.is_absolute());
        opt
    }
    pub fn save(&self, dir: &Path) -> io::Result<()> {
        save(&dir.join("desktop.json"), self, OPTIONS_LIMIT)
    }
    pub fn density(&self) -> f32 {
        match self.size_mode {
            0 => 0.87,
            2 => 1.13,
            _ => 1.0,
        }
    }
    pub fn dock_reserve(&self) -> f32 {
        10.0 + 76.0 * self.density()
    }
    pub fn finish(&self) -> Finish {
        match self.material {
            1 => Finish::Frost,
            2 => Finish::Solid,
            _ => Finish::Liquid,
        }
    }
}

#[derive(Clone, Copy, Default, Debug, Eq, PartialEq, Hash)]
pub enum Finish {
    #[default]
    Liquid,
    Frost,
    Solid,
}

#[derive(Clone, Copy, PartialEq, Eq, Hash, Debug, Serialize, Deserialize)]
pub enum Tile {
    Network,
    Bluetooth,
    Power,
    Input,
    Display,
    NightLight,
    Notifications,
    Hotspot,
    Sound,
    Accessibility,
}
impl Tile {
    pub const ALL: [Self; 10] = [
        Self::Network,
        Self::Bluetooth,
        Self::Power,
        Self::Input,
        Self::Display,
        Self::NightLight,
        Self::Notifications,
        Self::Hotspot,
        Self::Sound,
        Self::Accessibility,
    ];
    pub const DEFAULT: [Self; 4] = [Self::Network, Self::Bluetooth, Self::Power, Self::Input];
    pub fn spec(self) -> (&'static str, char, &'static str) {
        match self {
            Self::Network => ("网络", '\u{e701}', "ms-settings:network"),
            Self::Bluetooth => ("蓝牙", '\u{e702}', "ms-settings:bluetooth"),
            Self::Power => ("电源", '\u{e7e8}', "ms-settings:powersleep"),
            Self::Input => ("输入语言", '\u{e765}', "ms-settings:regionlanguage"),
            Self::Display => ("显示", '\u{e7f4}', "ms-settings:display"),
            Self::NightLight => ("夜间模式", '\u{e708}', "ms-settings:nightlight"),
            Self::Notifications => ("通知", '\u{ea8f}', "ms-settings:notifications"),
            Self::Hotspot => ("移动热点", '\u{e88a}', "ms-settings:network-mobilehotspot"),
            Self::Sound => ("声音", '\u{e767}', "ms-settings:sound"),
            Self::Accessibility => ("辅助功能", '\u{e776}', "ms-settings:easeofaccess"),
        }
    }
    pub fn load(dir: &Path) -> [Self; 4] {
        read::<[Self; 4]>(&dir.join("quick.json"), 2048)
            .ok()
            .filter(|tiles| tiles.iter().collect::<HashSet<_>>().len() == 4)
            .unwrap_or(Self::DEFAULT)
    }
    pub fn replace(tiles: &mut [Self; 4], slot: usize, tile: Self) {
        if let Some(i) = tiles.iter().position(|t| *t == tile) {
            tiles[i] = tiles[slot];
        }
        tiles[slot] = tile;
    }
}

#[derive(Clone, Debug, Default, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase", default)]
pub struct TrayLayout {
    pub pinned: Vec<String>,
    order: Vec<String>,
}
fn unique(keys: &mut Vec<String>) {
    let mut seen = HashSet::new();
    keys.retain(|k| !k.trim().is_empty() && seen.insert(k.clone()));
}
impl TrayLayout {
    pub fn load(dir: &Path) -> Self {
        let mut t: Self = read(&dir.join("tray.json"), LIST_LIMIT).unwrap_or_default();
        unique(&mut t.pinned);
        t.pinned.truncate(3);
        unique(&mut t.order);
        t
    }
    pub fn save(&self, dir: &Path) -> io::Result<()> {
        save(&dir.join("tray.json"), self, LIST_LIMIT)
    }
    pub fn toggle(&mut self, key: &str) -> bool {
        if let Some(index) = self.pinned.iter().position(|s| s == key) {
            self.pinned.remove(index);
        } else if self.pinned.len() < 3 && !key.trim().is_empty() {
            self.pinned.push(key.into())
        } else {
            return false;
        }
        true
    }
    pub fn order(&self, keys: &[String]) -> Vec<String> {
        let mut active: HashSet<_> = keys.iter().collect();
        self.order
            .iter()
            .chain(keys)
            .filter(|k| active.remove(*k))
            .cloned()
            .collect()
    }
    pub fn move_before(&mut self, key: &str, before: &str, active: &[String]) {
        if key.is_empty()
            || key == before
            || !active.iter().any(|k| k == key)
            || (!before.is_empty() && !active.iter().any(|k| k == before))
        {
            return;
        }
        self.order.extend_from_slice(active);
        unique(&mut self.order);
        self.order.retain(|k| k != key);
        self.order.insert(
            self.order
                .iter()
                .position(|k| k == before)
                .unwrap_or(self.order.len()),
            key.into(),
        );
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn compatibility() {
        let dir = std::env::temp_dir().join(format!("Cove-options-{}", std::process::id()));
        let path = dir.join("desktop.json");
        save(&path,&serde_json::json!({"Desktop":false,"MenuBar":false,"SizeMode":44,"Material":-5,"WallpaperPath":"relative.png","Future":{"Enabled":true}}),OPTIONS_LIMIT).unwrap();
        let opt = Options::load(&dir);
        assert!(
            opt.zoom
                && opt.animate
                && !opt.desktop
                && !opt.menu_bar
                && opt.wallpaper_path.is_none()
        );
        assert_eq!((opt.material, opt.size_mode), (0, 2));
        opt.save(&dir).unwrap();
        assert!(save(&path, &"x".repeat(65536), OPTIONS_LIMIT).is_err());
        assert_eq!(
            read::<Value>(&path, OPTIONS_LIMIT).unwrap()["Future"]["Enabled"],
            true
        );
        fs::remove_file(&path).unwrap();
        fs::remove_dir(dir).unwrap();
    }
    #[test]
    fn layouts() {
        let mut tiles = Tile::DEFAULT;
        Tile::replace(&mut tiles, 0, Tile::Input);
        assert_eq!(tiles[3], Tile::Network);
        let mut tray = TrayLayout::default();
        let active = ["a", "b", "c"].map(String::from);
        for key in &active {
            assert!(tray.toggle(key));
        }
        assert!(!tray.toggle("d"));
        tray.move_before("c", "a", &active);
        assert_eq!(tray.order(&active[..2]), ["a", "b"]);
        assert_eq!(tray.order(&active), ["c", "a", "b"]);
    }
}
