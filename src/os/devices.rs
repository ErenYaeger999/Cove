//! The system status worker never requests pairing, Wi-Fi location access or radio access.
use super::*;
use crate::ui::Status;
use std::{
    collections::HashSet,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::{self, Sender},
    },
    time::Duration,
};
use windows::{
    Devices::{
        Bluetooth::{BluetoothConnectionStatus, BluetoothDevice, BluetoothLEDevice},
        Enumeration::{DeviceInformation, DeviceInformationKind},
        Radios::{Radio, RadioKind, RadioState},
    },
    Foundation::IPropertyValue,
    Networking::Connectivity::{
        NetworkConnectivityLevel, NetworkInformation, NetworkStatusChangedEventHandler,
    },
    core::{GUID, HSTRING, Interface},
};
use windows_collections::IIterable;
use windows_sys::Win32::{
    Globalization::*, System::Power::*, UI::Input::KeyboardAndMouse::GetKeyboardLayout,
};

pub fn input() -> String {
    unsafe {
        let tid = GetWindowThreadProcessId(GetForegroundWindow(), null_mut());
        let language = GetKeyboardLayout(tid) as u32 & 0xffff;
        let mut s = [0; 12];
        if language == 0
            || GetLocaleInfoW(
                language,
                LOCALE_SISO639LANGNAME,
                s.as_mut_ptr(),
                s.len() as i32,
            ) <= 1
        {
            return "–".into();
        }
        let code = string(&s);
        if code == "zh" {
            "中".into()
        } else {
            code.to_uppercase()
        }
    }
}
fn battery(s: &mut Status) {
    let mut data = SYSTEM_POWER_STATUS::default();
    s.battery = if unsafe { GetSystemPowerStatus(&mut data) } != 0
        && data.BatteryFlag & 128 == 0
        && data.BatteryLifePercent <= 100
    {
        Some(data.BatteryLifePercent)
    } else {
        None
    };
    s.charging = data.ACLineStatus == 1 || data.BatteryFlag != 255 && data.BatteryFlag & 8 != 0;
}
fn network() -> (bool, bool) {
    if let Ok(p) = NetworkInformation::GetInternetConnectionProfile() {
        return (
            p.GetNetworkConnectivityLevel()
                .is_ok_and(|v| v != NetworkConnectivityLevel::None),
            p.IsWlanConnectionProfile().unwrap_or(false),
        );
    }
    if let Ok(profiles) = NetworkInformation::GetConnectionProfiles() {
        for p in profiles {
            if p.GetNetworkConnectivityLevel()
                .is_ok_and(|v| v != NetworkConnectivityLevel::None)
            {
                return (true, p.IsWlanConnectionProfile().unwrap_or(false));
            }
        }
    }
    (false, false)
}
fn bluetooth() -> Option<bool> {
    let mut state = None;
    for r in Radio::GetRadiosAsync().ok()?.join().ok()? {
        if r.Kind().ok() != Some(RadioKind::Bluetooth) {
            continue;
        }
        match r.State().ok() {
            Some(RadioState::On) => return Some(true),
            Some(RadioState::Off) => state = Some(false),
            _ => (),
        }
    }
    state
}
fn property(item: &DeviceInformation, key: &HSTRING) -> Option<IPropertyValue> {
    item.Properties().ok()?.Lookup(key).ok()?.cast().ok()
}
fn level(id: GUID) -> Option<u8> {
    let level = HSTRING::from("{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2");
    let q = HSTRING::from(format!(
        "System.Devices.ContainerId:=\"{{{id:?}}}\" AND System.Devices.Present:=System.StructuredQueryType.Boolean#True"
    ));
    let keys = IIterable::<HSTRING>::from(vec![level.clone()]);
    for item in DeviceInformation::FindAllAsyncWithKindAqsFilterAndAdditionalProperties(
        &q,
        &keys,
        DeviceInformationKind::Device,
    )
    .ok()?
    .join()
    .ok()?
    {
        if let Some(b) = property(&item, &level).and_then(|v| v.GetUInt8().ok())
            && b <= 100
        {
            return Some(b);
        }
    }
    None
}
pub fn connected() -> Vec<String> {
    let container = HSTRING::from("System.Devices.ContainerId");
    let keys = IIterable::<HSTRING>::from(vec![container.clone()]);
    let mut names = Vec::<String>::new();
    let mut seen = HashSet::new();
    let active = BluetoothConnectionStatus::Connected;
    for query in [
        BluetoothDevice::GetDeviceSelectorFromConnectionStatus(active),
        BluetoothLEDevice::GetDeviceSelectorFromConnectionStatus(active),
    ]
    .into_iter()
    .flatten()
    {
        let Ok(items) =
            DeviceInformation::FindAllAsyncAqsFilterAndAdditionalProperties(&query, &keys)
                .and_then(|op| op.join())
        else {
            continue;
        };
        for item in items {
            let mut name = item
                .Name()
                .unwrap_or_default()
                .to_string_lossy()
                .trim()
                .to_string();
            if name.is_empty() {
                continue;
            }
            if let Some(id) = property(&item, &container).and_then(|v| v.GetGuid().ok())
                && id != GUID::zeroed()
            {
                if !seen.insert(id) {
                    continue;
                }
                if let Some(n) = level(id) {
                    name.push_str(&format!("  ·  {n}%"))
                }
            }
            if !names.iter().any(|s| s.eq_ignore_ascii_case(&name)) {
                names.push(name)
            }
        }
    }
    names
}
fn read(s: &mut Status, watch: Option<&audio::Watch>, slow: bool) {
    s.input = input();
    battery(s);
    let v = watch.and_then(audio::Watch::level);
    s.volume = v.map(|v| v.0);
    s.muted = v.is_some_and(|v| v.1);
    s.output = watch.map(|w| w.name.clone()).unwrap_or_default();
    if slow {
        (s.connected, s.wireless) = network();
        s.bluetooth = bluetooth()
    }
}
pub fn snapshot() -> Status {
    let mut s = Status::default();
    let w = audio::Watch::new(mpsc::channel().0).ok();
    read(&mut s, w.as_ref(), true);
    s
}
pub struct Devices {
    tx: Sender<bool>,
    stop: Arc<AtomicBool>,
}
impl Devices {
    pub fn start(publish: impl Fn(Status) + Send + 'static) -> Self {
        let (tx, rx) = mpsc::channel::<bool>();
        let this = Self {
            tx: tx.clone(),
            stop: Arc::new(AtomicBool::new(false)),
        };
        let stop = this.stop.clone();
        std::thread::spawn(move || {
            let Ok(_com) = Apartment::init(false) else {
                return;
            };
            let net = tx.clone();
            let subscription = NetworkInformation::NetworkStatusChanged(
                &NetworkStatusChangedEventHandler::new(move |_| {
                    let _ = net.send(true);
                    Ok(())
                }),
            )
            .ok();
            let mut watch = audio::Watch::new(tx.clone()).ok();
            let mut next = 0;
            let mut s = Status::default();
            let mut rebind = false;
            while !stop.load(Ordering::Acquire) {
                let slow = now() >= next || rebind;
                if rebind || slow && s.volume.is_none() {
                    if let Some(w) = &mut watch {
                        w.bind()
                    } else {
                        watch = audio::Watch::new(tx.clone()).ok()
                    }
                }
                if slow {
                    next = now() + 15000
                }
                let mut fresh = s.clone();
                read(&mut fresh, watch.as_ref(), slow);
                if fresh != s {
                    s = fresh;
                    publish(s.clone());
                }
                rebind = rx
                    .recv_timeout(Duration::from_millis(next.saturating_sub(now())))
                    .unwrap_or(false);
                for event in rx.try_iter() {
                    rebind |= event
                }
            }
            if let Some(id) = subscription {
                let _ = NetworkInformation::RemoveNetworkStatusChanged(id);
            }
        });
        this
    }
    pub fn refresh(&self, all: bool) {
        let _ = self.tx.send(all);
    }
}
impl Drop for Devices {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        self.refresh(false)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn read_without_changing_the_default_endpoint() {
        let _com = Apartment::init(false).unwrap();
        let s = snapshot();
        assert!(
            !s.input.is_empty()
                && s.battery.is_none_or(|n| n <= 100)
                && s.volume.is_none_or(|n| n <= 100)
        );
        let _ = audio::outputs();
        let _ = audio::mixers();
    }
}
