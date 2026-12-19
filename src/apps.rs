//! Pure grouping and stable user ordering. No launch target is read from dock.json.
use crate::config;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{HashMap, HashSet},
    path::Path,
};

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Link {
    pub name: String,
    pub launch: String,
    pub app_id: String,
    pub exe: String,
    pub args: String,
    pub hidden: bool,
    pub local: bool,
}
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Window {
    pub hwnd: isize,
    pub pid: u32,
    pub title: String,
    pub name: String,
    pub app_id: String,
    pub exe: String,
    pub active: bool,
    pub alert: bool,
}
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct App {
    pub key: String,
    pub id: String,
    pub name: String,
    pub pin: Option<Link>,
    pub windows: Vec<Window>,
    pub members: Vec<App>,
    pub ambiguous: bool,
    pub needs_profile: bool,
}
pub fn same(a: &str, b: &str) -> bool {
    !a.trim().is_empty() && (a.eq_ignore_ascii_case(b) || a.to_uppercase() == b.to_uppercase())
}
pub fn hash(key: &str) -> String {
    format!("{:X}", Sha256::digest(key.to_uppercase().as_bytes()))
}
pub fn valid_id(id: &str) -> bool {
    id.len() == 64 && id.as_bytes().iter().all(u8::is_ascii_hexdigit)
}
pub fn file_name(exe: &str) -> &str {
    exe.rsplit(['\\', '/']).next().unwrap_or_default()
}
fn friendly(name: &str) -> String {
    match name.trim().to_lowercase().as_str() {
        "cloudmusic" => "网易云音乐",
        "file explorer" | "explorer" => "文件资源管理器",
        "clash-verge" => "Clash Verge",
        "设置" => "Windows 设置",
        _ => name.trim(),
    }
    .to_owned()
}
impl Link {
    pub fn same_target(&self, other: &Self) -> bool {
        self.args == other.args
            && self.app_id.eq_ignore_ascii_case(&other.app_id)
            && if self.exe.is_empty() || other.exe.is_empty() {
                !self.app_id.is_empty()
            } else {
                same(&self.exe, &other.exe)
            }
    }
    pub fn key(&self) -> String {
        format!("pin:{}", self.launch)
    }
    fn score(&self, w: &Window) -> u8 {
        let id = same(&self.app_id, &w.app_id);
        if !id && !self.app_id.is_empty() && !w.app_id.is_empty() {
            return 0;
        }
        let path = same(&self.exe, &w.exe);
        let explorer = same(file_name(&w.exe), "explorer.exe")
            && same(&self.app_id, "Microsoft.Windows.Explorer");
        (id as u8) * 8 + (path as u8) * 4 + (explorer as u8) * 2
    }
}
fn key_for(id: &str, exe: &str, hwnd: isize) -> String {
    if !id.is_empty() {
        format!("id:{id}")
    } else if !exe.is_empty() {
        format!("exe:{exe}")
    } else {
        format!("window:{hwnd}")
    }
}
impl App {
    pub fn pinned(&self) -> bool {
        self.pin.as_ref().is_some_and(|l| !l.hidden)
    }
    pub fn group(&self) -> bool {
        !self.members.is_empty()
    }
    pub fn active(&self) -> bool {
        self.windows.iter().any(|w| w.active)
    }
    pub fn running(&self) -> bool {
        !self.windows.is_empty()
    }
    pub fn exe(&self) -> &str {
        self.pin
            .as_ref()
            .map(|l| l.exe.as_str())
            .filter(|s| !s.is_empty())
            .or_else(|| self.windows.first().map(|w| w.exe.as_str()))
            .unwrap_or_default()
    }
    pub fn app_id(&self) -> &str {
        self.pin
            .as_ref()
            .map(|l| l.app_id.as_str())
            .filter(|s| !s.is_empty())
            .or_else(|| self.windows.first().map(|w| w.app_id.as_str()))
            .unwrap_or_default()
    }
    pub fn can_still_close(&self, current: &Self) -> bool {
        self.key == current.key
            && self.pin == current.pin
            && self.can_close()
            && current.can_close()
            && self.windows.iter().all(|old| {
                current.windows.iter().any(|new| {
                    old.hwnd == new.hwnd && old.pid == new.pid && old.app_id == new.app_id
                })
            })
    }
    pub fn can_close(&self) -> bool {
        let Some(first) = self.windows.first() else {
            return false;
        };
        if self.group() {
            return false;
        }
        if self.windows.len() == 1 {
            return true;
        }
        if self.ambiguous {
            return false;
        }
        if !first.app_id.is_empty() {
            return self
                .pin
                .as_ref()
                .is_none_or(|l| l.app_id.is_empty() || same(&l.app_id, &first.app_id))
                && self.windows.iter().all(|w| same(&w.app_id, &first.app_id));
        }
        self.pin.as_ref().is_none_or(|l| {
            l.args.trim().is_empty()
                && (l.app_id.is_empty() || same(&l.app_id, "Microsoft.Windows.Explorer"))
        }) && self
            .windows
            .iter()
            .all(|w| w.app_id.is_empty() && same(&first.exe, &w.exe))
    }
}

pub fn group(mut links: Vec<Link>, windows: Vec<Window>, previous: &[App]) -> Vec<App> {
    let mut seen = HashSet::new();
    links.retain(|l| seen.insert(l.launch.to_uppercase()));
    let mut buckets = vec![Vec::new(); links.len()];
    let mut ids: HashMap<String, HashSet<String>> = HashMap::new();
    for (exe, id) in links
        .iter()
        .map(|l| (&l.exe, &l.app_id))
        .chain(windows.iter().map(|w| (&w.exe, &w.app_id)))
    {
        if !exe.is_empty() && !id.is_empty() {
            ids.entry(exe.to_uppercase())
                .or_default()
                .insert(id.to_uppercase());
        }
    }
    let mut shared: HashSet<_> = ids
        .into_iter()
        .filter(|(_, v)| v.len() > 1)
        .map(|(k, _)| k)
        .collect();
    for old in previous
        .iter()
        .filter(|a| a.needs_profile)
        .flat_map(|a| &a.windows)
    {
        if windows
            .iter()
            .any(|w| w.hwnd == old.hwnd && w.pid == old.pid && same(&w.exe, &old.exe))
        {
            shared.insert(old.exe.to_uppercase());
        }
    }
    let needs = |exe: &str, id: &str| {
        shared.contains(&exe.to_uppercase())
            && !id.contains('!')
            && !same(id, "Microsoft.Windows.Explorer")
            && !same(file_name(exe), "explorer.exe")
    };
    let mut rest = Vec::<App>::new();
    let mut handles = HashSet::new();
    for w in windows.into_iter().filter(|w| handles.insert(w.hwnd)) {
        let (mut best, mut index, mut uncertain) = (0, 0, false);
        for (i, link) in links.iter().enumerate() {
            let score = link.score(&w);
            if score == 0 || score < best {
                continue;
            }
            if score > best {
                best = score;
                index = i;
                uncertain = false;
                continue;
            }
            let old = &links[index];
            if !link.same_target(old) || !link.exe.eq_ignore_ascii_case(&old.exe) {
                uncertain = true;
            }
            if old.hidden && !link.hidden {
                index = i;
            }
        }
        if best != 0 {
            if best < 8
                && (shared.contains(&w.exe.to_uppercase()) || !links[index].args.trim().is_empty())
            {
                uncertain = true
            }
            if !uncertain {
                buckets[index].push(w);
                continue;
            }
        }
        let key = key_for(&w.app_id, &w.exe, w.hwnd);
        let slot = match rest.iter().position(|a| same(&a.key, &key)) {
            Some(n) => &mut rest[n],
            None => {
                rest.push(App {
                    id: if key.starts_with("window:") {
                        key.clone()
                    } else {
                        hash(&key)
                    },
                    key,
                    name: friendly(&w.name),
                    ..Default::default()
                });
                rest.last_mut().unwrap()
            }
        };
        slot.ambiguous |= uncertain;
        slot.needs_profile |= needs(&w.exe, &w.app_id);
        slot.windows.push(w);
    }
    let mut apps = Vec::new();
    for (link, windows) in links.into_iter().zip(buckets) {
        if link.hidden && windows.is_empty() {
            continue;
        }
        let key = link.key();
        let id = if link.local
            && link.args.trim().is_empty()
            && (!link.app_id.is_empty() || !link.exe.is_empty())
        {
            hash(&key_for(&link.app_id, &link.exe, 0))
        } else {
            hash(&key)
        };
        let needs_profile =
            needs(&link.exe, &link.app_id) || windows.iter().any(|w| needs(&w.exe, &w.app_id));
        apps.push(App {
            key,
            id,
            name: friendly(link.name.strip_suffix(".lnk").unwrap_or(&link.name)),
            pin: Some(link),
            windows,
            needs_profile,
            ..Default::default()
        });
    }
    rest.sort_by_key(|a| {
        previous
            .iter()
            .position(|p| same(&p.key, &a.key))
            .unwrap_or(usize::MAX)
    });
    apps.extend(rest);
    let local = |a: &App| a.pin.as_ref().is_some_and(|p| p.local);
    let mut used: HashSet<_> = apps
        .iter()
        .filter(|a| !local(a))
        .map(|a| a.id.clone())
        .collect();
    for a in apps.iter_mut().filter(|a| local(a)) {
        if !used.insert(a.id.clone()) {
            a.id = hash(&a.key)
        }
    }
    apps.sort_by_key(|a| !a.pinned());
    apps
}

#[derive(Default, Clone, Debug, Serialize, Deserialize)]
pub struct Order(pub Vec<Vec<String>>);
impl Order {
    pub fn load(dir: &Path) -> Self {
        let rows: Vec<Option<Vec<Option<String>>>> =
            config::read(&dir.join("dock.json"), config::LIST_LIMIT).unwrap_or_default();
        let mut seen = HashSet::new();
        Self(
            rows.into_iter()
                .flatten()
                .map(|row| {
                    row.into_iter()
                        .flatten()
                        .filter(|s| valid_id(s) && seen.insert(s.clone()))
                        .collect::<Vec<_>>()
                })
                .filter(|v| !v.is_empty())
                .collect(),
        )
    }
    pub fn save(&self, dir: &Path) -> std::io::Result<()> {
        let persistent: Vec<_> = self
            .0
            .iter()
            .map(|v| v.iter().filter(|k| valid_id(k)).collect::<Vec<_>>())
            .filter(|v| !v.is_empty())
            .collect();
        config::save(&dir.join("dock.json"), &persistent, config::LIST_LIMIT)
    }
    pub fn project(&self, apps: &[App]) -> Vec<App> {
        let mut slots = Vec::new();
        let mut pending = apps.iter().map(Some).collect::<Vec<_>>();
        for row in &self.0 {
            let mut members = Vec::new();
            for id in row {
                if let Some(a) = pending
                    .iter_mut()
                    .find(|a| a.is_some_and(|a| &a.id == id))
                    .and_then(Option::take)
                {
                    members.push(a.clone())
                }
            }
            match members.len() {
                0 => (),
                1 => slots.push(members.pop().unwrap()),
                _ => slots.push(App {
                    key: format!("group:{}", row[0]),
                    id: members[0].id.clone(),
                    name: format!(
                        "{}、{}{}",
                        members[0].name,
                        members[1].name,
                        if members.len() > 2 { " 等" } else { "" }
                    ),
                    windows: members.iter().flat_map(|a| a.windows.clone()).collect(),
                    members,
                    ..Default::default()
                }),
            }
        }
        slots.extend(pending.into_iter().flatten().cloned());
        slots
    }
    fn index(&self, id: &str) -> Option<usize> {
        self.0.iter().position(|row| row.iter().any(|s| s == id))
    }
    pub fn grouped(&self, id: &str) -> bool {
        self.index(id).is_some_and(|i| self.0[i].len() > 1)
    }
    pub fn arrange(&mut self, raw: &[App], from: &str, to: &str, merge: bool) {
        if from == to {
            return;
        }
        for a in raw {
            if self.index(&a.id).is_none() {
                self.0.push(vec![a.id.clone()])
            }
        }
        let (Some(i), Some(j)) = (self.index(from), self.index(to)) else {
            return;
        };
        if i == j {
            return;
        }
        let row = self.0.remove(i);
        if merge {
            self.0[if j > i { j - 1 } else { j }].extend(row)
        } else {
            self.0.insert(j, row)
        }
    }
    pub fn split(&mut self, id: &str) {
        if let Some(i) = self.index(id) {
            let row = self.0.remove(i);
            self.0.splice(i..i, row.into_iter().map(|x| vec![x]));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn window(id: &str, hwnd: isize) -> Window {
        Window {
            hwnd,
            app_id: id.into(),
            exe: "C:\\test.exe".into(),
            name: id.into(),
            ..Default::default()
        }
    }
    #[test]
    fn stale_close_menu_cannot_target_a_reused_window_or_changed_profile() {
        let a = group(vec![], vec![window("browser", 123)], &[]).remove(0);
        assert!(a.can_still_close(&a));
        let mut next = a.clone();
        next.windows[0].pid += 1;
        assert!(!a.can_still_close(&next));
        let mut next = a.clone();
        next.windows[0].app_id = "other".into();
        assert!(!a.can_still_close(&next));
        next.windows.clear();
        assert!(!a.can_still_close(&next));
    }
    #[test]
    fn profile_collision_and_stable_positions() {
        let pins = vec![Link {
            launch: "work.lnk".into(),
            exe: "C:\\test.exe".into(),
            app_id: "work".into(),
            ..Default::default()
        }];
        let apps = group(
            pins,
            vec![window("other", 1), window("work", 2), window("", 3)],
            &[],
        );
        assert_eq!(apps.len(), 3);
        assert_eq!(apps[0].windows[0].hwnd, 2);
        assert!(apps[1].needs_profile && apps[2].ambiguous);
        let next = group(vec![], vec![window("", 3), window("other", 1)], &apps);
        assert_eq!(next[0].key, "id:other");
        assert!(next[0].needs_profile);
    }
    #[test]
    fn hidden_pins_and_missing_members() {
        let pins = vec![Link {
            hidden: true,
            launch: "test.lnk".into(),
            app_id: "test".into(),
            ..Default::default()
        }];
        assert!(group(pins.clone(), vec![], &[]).is_empty());
        let apps = group(pins, vec![window("test", 1), window("other", 2)], &[]);
        let mut order = Order::default();
        order.arrange(&apps, &apps[0].id, &apps[1].id, true);
        assert!(order.project(&apps)[0].group());
        assert_eq!(order.project(&apps[1..]).len(), 1);
        order.split(&apps[0].id);
        assert_eq!(order.project(&apps).len(), 2);
    }
}
