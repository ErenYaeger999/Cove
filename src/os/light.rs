//! Monitor-specific brightness. No display handle survives a read or write.
//! Only a successful read authorizes a write to the same physical path.
use super::*;
use std::{
    collections::BTreeMap,
    sync::mpsc::{self, Sender},
};
use windows::{
    Win32::System::{
        Com::*,
        Rpc::{RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE},
        Variant::VARIANT,
        Wmi::*,
    },
    core::{BSTR, PCWSTR, w},
};
use windows_sys::Win32::Devices::Display::*;

#[derive(Clone, Debug, PartialEq, Eq)]
struct Route {
    internal: bool,
    adapter: (i32, u32),
    target: u32,
    path: String,
}
fn resolve(display: &str) -> Option<Route> {
    unsafe {
        let (mut p, mut m) = (0, 0);
        if GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut p, &mut m) != 0
            || !(1..=1024).contains(&p)
            || !(1..=4096).contains(&m)
        {
            return None;
        }
        let mut paths = vec![DISPLAYCONFIG_PATH_INFO::default(); p as usize];
        let mut modes = vec![DISPLAYCONFIG_MODE_INFO::default(); m as usize];
        if QueryDisplayConfig(
            QDC_ONLY_ACTIVE_PATHS,
            &mut p,
            paths.as_mut_ptr(),
            &mut m,
            modes.as_mut_ptr(),
            null_mut(),
        ) != 0
        {
            return None;
        }
        let mut route = None;
        let mut embedded = 0;
        for path in paths.into_iter().take(p as usize) {
            let t = path.targetInfo;
            let internal = matches!(
                t.outputTechnology,
                DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS
                    | DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                    | DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED
                    | DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL
            );
            if internal {
                embedded += 1
            }
            let mut source = DISPLAYCONFIG_SOURCE_DEVICE_NAME {
                header: DISPLAYCONFIG_DEVICE_INFO_HEADER {
                    r#type: DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size: size_of::<DISPLAYCONFIG_SOURCE_DEVICE_NAME>() as u32,
                    adapterId: path.sourceInfo.adapterId,
                    id: path.sourceInfo.id,
                },
                ..Default::default()
            };
            if DisplayConfigGetDeviceInfo(&mut source.header) != 0 {
                return None;
            }
            if !string(&source.viewGdiDeviceName).eq_ignore_ascii_case(display) {
                continue;
            }
            if route.is_some() || t.targetAvailable == 0 {
                return None;
            }
            let mut target = DISPLAYCONFIG_TARGET_DEVICE_NAME {
                header: DISPLAYCONFIG_DEVICE_INFO_HEADER {
                    r#type: DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size: size_of::<DISPLAYCONFIG_TARGET_DEVICE_NAME>() as u32,
                    adapterId: t.adapterId,
                    id: t.id,
                },
                ..Default::default()
            };
            if DisplayConfigGetDeviceInfo(&mut target.header) != 0 {
                return None;
            }
            let path = string(&target.monitorDevicePath);
            if path.trim().is_empty() {
                return None;
            }
            route = Some(Route {
                internal,
                adapter: (t.adapterId.HighPart, t.adapterId.LowPart),
                target: t.id,
                path,
            })
        }
        route.filter(|v| !v.internal || embedded == 1)
    }
}
#[derive(Clone, Debug)]
pub struct Light {
    display: String,
    route: Route,
    instance: String,
    pub level: u8,
}
fn percent(min: u32, n: u32, max: u32) -> Option<u8> {
    if max <= min || !(min..=max).contains(&n) {
        return None;
    }
    let range = (max - min) as u64;
    Some((((n - min) as u64 * 100 + range / 2) / range) as u8)
}
fn native_level(min: u32, n: u8, max: u32) -> u32 {
    min + (((max - min) as u64 * n as u64 + 50) / 100) as u32
}
struct Physical(PHYSICAL_MONITOR);
impl Drop for Physical {
    fn drop(&mut self) {
        unsafe {
            DestroyPhysicalMonitors(1, &self.0);
        }
    }
}
impl Light {
    fn read(display: &str) -> Option<Self> {
        let mut this = Self {
            display: display.to_owned(),
            route: resolve(display)?,
            instance: String::new(),
            level: 0,
        };
        this.access(None)?;
        Some(this)
    }
    fn access(&mut self, value: Option<u8>) -> Option<()> {
        if value.is_some_and(|n| n > 100)
            || value.is_some() && resolve(&self.display).as_ref() != Some(&self.route)
        {
            return None;
        }
        if self.route.internal {
            return self.wmi(value);
        }
        let screen = Screen::list(true)
            .into_iter()
            .find(|s| s.device.eq_ignore_ascii_case(&self.display))?;
        unsafe {
            let h = screen.monitor as HMONITOR;
            let mut count = 0;
            let mut physical = PHYSICAL_MONITOR::default();
            if GetNumberOfPhysicalMonitorsFromHMONITOR(h, &mut count) == 0
                || count != 1
                || GetPhysicalMonitorsFromHMONITOR(h, 1, &mut physical) == 0
            {
                return None;
            }
            let p = Physical(physical);
            let id = p.0.hPhysicalMonitor;
            let (mut flags, mut temps) = (0, 0);
            if value.is_none()
                && (GetMonitorCapabilities(id, &mut flags, &mut temps) == 0
                    || flags & MC_CAPS_BRIGHTNESS == 0)
            {
                return None;
            }
            let (mut min, mut current, mut max) = (0, 0, 0);
            if GetMonitorBrightness(id, &mut min, &mut current, &mut max) == 0 {
                return None;
            }
            self.level = percent(min, current, max)?;
            if resolve(&self.display).as_ref() != Some(&self.route) {
                return None;
            }
            if let Some(n) = value {
                let target = native_level(min, n, max);
                if target != current && SetMonitorBrightness(id, target) == 0 {
                    return None;
                }
                self.level = percent(min, target, max)?;
            }
            Some(())
        }
    }
    fn wmi(&mut self, value: Option<u8>) -> Option<()> {
        fn get(obj: &IWbemClassObject, name: PCWSTR) -> Option<VARIANT> {
            let mut v = VARIANT::default();
            unsafe { obj.Get(name, 0, &mut v, None, None).ok()? }
            Some(v)
        }
        unsafe {
            let locator: IWbemLocator =
                CoCreateInstance(&WbemLocator, None, CLSCTX_INPROC_SERVER).ok()?;
            let empty = BSTR::new();
            let service = locator
                .ConnectServer(
                    &BSTR::from(r"ROOT\WMI"),
                    &empty,
                    &empty,
                    &empty,
                    0,
                    &empty,
                    None,
                )
                .ok()?;
            CoSetProxyBlanket(
                &service,
                RPC_C_AUTHN_WINNT,
                RPC_C_AUTHZ_NONE,
                None,
                RPC_C_AUTHN_LEVEL_CALL,
                RPC_C_IMP_LEVEL_IMPERSONATE,
                None,
                EOAC_NONE,
            )
            .ok()?;
            let q = if value.is_some() {
                "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE"
            } else {
                "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE"
            };
            let list = service
                .ExecQuery(
                    &BSTR::from("WQL"),
                    &BSTR::from(q),
                    WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY,
                    None,
                )
                .ok()?;
            let mut rows = [None, None];
            let mut count = 0;
            // WBEM_S_FALSE means end of enumeration, not a timeout with one object pending.
            if list.Next(2500, &mut rows, &mut count).0 != WBEM_S_FALSE.0 || count != 1 {
                return None;
            }
            let row = rows[0].as_ref()?;
            let instance = BSTR::try_from(&get(row, w!("InstanceName"))?)
                .ok()?
                .to_string();
            if instance.trim().is_empty() {
                return None;
            }
            if let Some(n) = value {
                if !self.instance.eq_ignore_ascii_case(&instance) {
                    return None;
                }
                let path = BSTR::try_from(&get(row, w!("__PATH"))?).ok()?;
                let mut class = None;
                service
                    .GetObject(
                        &BSTR::from("WmiMonitorBrightnessMethods"),
                        WBEM_GENERIC_FLAG_TYPE(0),
                        None,
                        Some(&mut class),
                        None,
                    )
                    .ok()?;
                let mut input = None;
                class?
                    .GetMethod(w!("WmiSetBrightness"), 0, &mut input, null_mut())
                    .ok()?;
                let input = input?.SpawnInstance(0).ok()?;
                input.Put(w!("Timeout"), 0, &VARIANT::from(0i32), 0).ok()?;
                input.Put(w!("Brightness"), 0, &VARIANT::from(n), 0).ok()?;
                if resolve(&self.display).as_ref() != Some(&self.route) {
                    return None;
                }
                let mut result = None;
                service
                    .ExecMethod(
                        &path,
                        &BSTR::from("WmiSetBrightness"),
                        WBEM_GENERIC_FLAG_TYPE(0),
                        None,
                        &input,
                        Some(&mut result),
                        None,
                    )
                    .ok()?;
                if u32::try_from(&get(&result?, w!("ReturnValue"))?).ok()? != 0 {
                    return None;
                }
                self.level = n;
            } else {
                let n = u32::try_from(&get(row, w!("CurrentBrightness"))?).ok()?;
                if n > 100 {
                    return None;
                }
                self.instance = instance;
                self.level = n as u8;
            }
            Some(())
        }
    }
}

struct Query {
    display: String,
    id: u64,
    write: Option<(Light, u8)>,
}
pub struct Lighting(Sender<Query>);
impl Lighting {
    pub fn start(publish: impl Fn(String, u64, Option<Light>) + Send + 'static) -> Self {
        let (tx, rx) = mpsc::channel::<Query>();
        std::thread::spawn(move || {
            let _com = Apartment::init(false);
            let mut pending = BTreeMap::new();
            loop {
                if pending.is_empty() {
                    let Ok(q) = rx.recv() else { return };
                    pending.insert(q.display.clone(), q);
                }
                for q in rx.try_iter() {
                    pending.insert(q.display.clone(), q);
                }
                let Some((_, q)) = pending.pop_first() else {
                    continue;
                };
                let light = match q.write {
                    Some((mut light, n)) => light.access(Some(n)).map(|_| light),
                    None => Light::read(&q.display),
                };
                publish(q.display, q.id, light);
            }
        });
        Self(tx)
    }
    pub fn read(&self, display: &str, id: u64) {
        let _ = self.0.send(Query {
            display: display.to_owned(),
            id,
            write: None,
        });
    }
    pub fn write(&self, light: &Light, n: u8, id: u64) {
        let _ = self.0.send(Query {
            display: light.display.clone(),
            id,
            write: Some((light.clone(), n)),
        });
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn monitor_ranges_are_bounded_and_round_to_native_steps() {
        assert_eq!(percent(100, 300, 500), Some(50));
        assert_eq!(percent(0, 2, 1), None);
        assert_eq!(percent(1, 1, 1), None);
        for n in 0..=100 {
            assert_eq!(percent(0, native_level(0, n, u32::MAX), u32::MAX), Some(n));
        }
    }
}
