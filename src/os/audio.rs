//! Core Audio. Callbacks only wake the status worker. Mixers own their channel
//! references for exactly the lifetime of the per-application menu.
use super::*;
use std::{collections::BTreeMap, sync::mpsc::Sender};
use windows::{
    Win32::{
        Foundation::PROPERTYKEY,
        Media::Audio::{Endpoints::*, *},
        System::Com::{CLSCTX_ALL, CLSCTX_INPROC_SERVER, CoCreateInstance, STGM_READ},
    },
    core::{GUID, HRESULT, IUnknown, IUnknown_Vtbl, Interface, PCWSTR, Result, implement},
};
fn enumerator() -> Result<IMMDeviceEnumerator> {
    unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_INPROC_SERVER) }
}
fn id(device: &IMMDevice) -> Option<String> {
    unsafe {
        let value = device.GetId().ok()?;
        let id = value.to_string().ok();
        windows_sys::Win32::System::Com::CoTaskMemFree(value.0.cast());
        id
    }
}
fn name(device: &IMMDevice) -> Option<String> {
    let props = unsafe { device.OpenPropertyStore(STGM_READ) }.ok()?;
    shell::property(
        &props,
        PROPERTYKEY {
            fmtid: GUID::from_u128(0xa45c254e_df1c_4efd_8020_67d146a850e0),
            pid: 14,
        },
    )
}
#[derive(Clone, Debug)]
pub struct Device {
    pub name: String,
    pub id: String,
    pub console: bool,
    pub media: bool,
}
fn roles(devices: &IMMDeviceEnumerator) -> (Option<String>, Option<String>) {
    let get = |role| unsafe {
        devices
            .GetDefaultAudioEndpoint(eRender, role)
            .ok()
            .and_then(|d| id(&d))
    };
    (get(eConsole), get(eMultimedia))
}
pub fn outputs() -> Result<Vec<Device>> {
    let dev = enumerator()?;
    let (console, media) = roles(&dev);
    unsafe {
        let items = dev.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)?;
        let mut out = Vec::new();
        for i in 0..items.GetCount()?.min(256) {
            if let Ok(d) = items.Item(i)
                && let (Some(name), Some(id)) = (name(&d), id(&d))
            {
                out.push(Device {
                    console: console.as_ref() == Some(&id),
                    media: media.as_ref() == Some(&id),
                    name,
                    id,
                });
            }
        }
        Ok(out)
    }
}
// Windows exposes no public setter for default render roles. This optional
// interface is isolated here. Recheck both roles, never write eCommunications.
#[repr(transparent)]
#[derive(Clone)]
struct Policy(IUnknown);
#[repr(C)]
struct PolicyVtable {
    base: IUnknown_Vtbl,
    before_default: [usize; 10],
    set_default: unsafe extern "system" fn(*mut std::ffi::c_void, PCWSTR, ERole) -> HRESULT,
}
unsafe impl Interface for Policy {
    type Vtable = PolicyVtable;
    const IID: GUID = GUID::from_u128(0xf8679f50_850a_41cf_9c72_430f290290c8);
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Applied {
    Complete,
    Partial,
    Failed,
}
fn apply_output(
    mut read: impl FnMut() -> (bool, bool),
    mut set: impl FnMut(ERole) -> bool,
) -> Applied {
    let (console, media) = read();
    if console && media {
        return Applied::Complete;
    }
    if (console || set(eConsole)) && !media {
        set(eMultimedia);
    }
    match read() {
        (true, true) => Applied::Complete,
        (false, false) => Applied::Failed,
        _ => Applied::Partial,
    }
}
pub fn select(target: &str) -> Applied {
    if !outputs().is_ok_and(|items| items.iter().any(|d| d.id == target)) {
        return Applied::Failed;
    }
    let Ok(dev) = enumerator() else {
        return Applied::Failed;
    };
    let policy: Result<Policy> = unsafe {
        CoCreateInstance(
            &GUID::from_u128(0x870af99c_171d_4f9e_af0d_e63df40c2bc9),
            None,
            CLSCTX_ALL,
        )
    };
    apply_output(
        || {
            let (c, m) = roles(&dev);
            (c.as_deref() == Some(target), m.as_deref() == Some(target))
        },
        |role| {
            policy.as_ref().is_ok_and(|p| unsafe {
                (p.vtable().set_default)(p.as_raw(), PCWSTR(wide(target).as_ptr()), role).is_ok()
            })
        },
    )
}
pub fn endpoint() -> Result<IAudioEndpointVolume> {
    unsafe {
        enumerator()?
            .GetDefaultAudioEndpoint(eRender, eConsole)?
            .Activate(CLSCTX_ALL, None)
    }
}
pub fn change(value: Option<u8>) -> Result<()> {
    let endpoint = endpoint()?;
    unsafe {
        match value {
            None => endpoint.SetMute(!endpoint.GetMute()?.as_bool(), null()),
            Some(n) => {
                endpoint.SetMasterVolumeLevelScalar(n.min(100) as f32 / 100., null())?;
                if n != 0 && endpoint.GetMute()?.as_bool() {
                    endpoint.SetMute(false, null())?
                }
                Ok(())
            }
        }
    }
}

#[implement(IAudioEndpointVolumeCallback)]
struct VolumeSignal(Sender<bool>);
impl IAudioEndpointVolumeCallback_Impl for VolumeSignal_Impl {
    fn OnNotify(&self, _: *mut AUDIO_VOLUME_NOTIFICATION_DATA) -> Result<()> {
        let _ = self.0.send(false);
        Ok(())
    }
}
#[implement(IMMNotificationClient)]
struct DeviceSignal(Sender<bool>);
impl DeviceSignal {
    fn changed(&self) -> Result<()> {
        let _ = self.0.send(true);
        Ok(())
    }
}
impl IMMNotificationClient_Impl for DeviceSignal_Impl {
    fn OnDeviceAdded(&self, _: &PCWSTR) -> Result<()> {
        self.changed()
    }
    fn OnDeviceRemoved(&self, _: &PCWSTR) -> Result<()> {
        self.changed()
    }
    fn OnDeviceStateChanged(&self, _: &PCWSTR, _: DEVICE_STATE) -> Result<()> {
        self.changed()
    }
    fn OnDefaultDeviceChanged(&self, _: EDataFlow, _: ERole, _: &PCWSTR) -> Result<()> {
        self.changed()
    }
    fn OnPropertyValueChanged(&self, _: &PCWSTR, _: &PROPERTYKEY) -> Result<()> {
        Ok(())
    }
}
pub struct Watch {
    dev: IMMDeviceEnumerator,
    devices: IMMNotificationClient,
    signal: IAudioEndpointVolumeCallback,
    output: Option<IAudioEndpointVolume>,
    pub name: String,
}
impl Watch {
    pub fn new(tx: Sender<bool>) -> Result<Self> {
        let dev = enumerator()?;
        let devices: IMMNotificationClient = DeviceSignal(tx.clone()).into();
        let signal = VolumeSignal(tx).into();
        unsafe {
            let _ = dev.RegisterEndpointNotificationCallback(&devices);
        }
        let mut watcher = Self {
            dev,
            devices,
            signal,
            output: None,
            name: String::new(),
        };
        watcher.bind();
        Ok(watcher)
    }
    fn clear(&mut self) {
        if let Some(v) = self.output.take() {
            unsafe {
                let _ = v.UnregisterControlChangeNotify(&self.signal);
            }
        }
        self.name.clear();
    }
    pub fn bind(&mut self) {
        self.clear();
        unsafe {
            if let Ok(dev) = self.dev.GetDefaultAudioEndpoint(eRender, eConsole)
                && let Ok(out) = dev.Activate::<IAudioEndpointVolume>(CLSCTX_ALL, None)
            {
                let _ = out.RegisterControlChangeNotify(&self.signal);
                self.name = name(&dev).unwrap_or_default();
                self.output = Some(out);
            }
        }
    }
    pub fn level(&self) -> Option<(u8, bool)> {
        let v = self.output.as_ref()?;
        unsafe {
            Some((
                (v.GetMasterVolumeLevelScalar().ok()? * 100.).round() as u8,
                v.GetMute().ok()?.as_bool(),
            ))
        }
    }
}
impl Drop for Watch {
    fn drop(&mut self) {
        self.clear();
        unsafe {
            let _ = self
                .dev
                .UnregisterEndpointNotificationCallback(&self.devices);
        }
    }
}

pub struct Mixer {
    pub name: String,
    pub level: u8,
    pub muted: bool,
    channels: Vec<ISimpleAudioVolume>,
}
impl Mixer {
    pub fn set(&mut self, value: Option<u8>) -> bool {
        let mut ok = true;
        for v in &self.channels {
            ok &= unsafe {
                if let Some(n) = value {
                    v.SetMasterVolume(n.min(100) as f32 / 100., null())
                } else {
                    v.SetMute(!self.muted, null())
                }
            }
            .is_ok();
        }
        if ok {
            if let Some(n) = value {
                self.level = n.min(100)
            } else {
                self.muted = !self.muted
            }
        }
        ok
    }
}
pub fn mixers() -> Result<Vec<Mixer>> {
    unsafe {
        let dev = enumerator()?.GetDefaultAudioEndpoint(eRender, eConsole)?;
        let manager: IAudioSessionManager2 = dev.Activate(CLSCTX_ALL, None)?;
        let list = manager.GetSessionEnumerator()?;
        let mut map = BTreeMap::new();
        for i in 0..list.GetCount()?.min(512) {
            let Ok(raw) = list.GetSession(i) else {
                continue;
            };
            let (Ok(session), Ok(channel)) = (
                raw.cast::<IAudioSessionControl2>(),
                raw.cast::<ISimpleAudioVolume>(),
            ) else {
                continue;
            };
            if session
                .GetState()
                .is_ok_and(|v| v == AudioSessionStateExpired)
            {
                continue;
            }
            let (Ok(pid), Ok(value), Ok(mute)) = (
                session.GetProcessId(),
                channel.GetMasterVolume(),
                channel.GetMute(),
            ) else {
                continue;
            };
            let name = if session.IsSystemSoundsSession().0 == 0 {
                "系统声音".to_owned()
            } else if let Some(path) = exe(pid) {
                path.file_stem()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .to_string()
            } else {
                continue;
            };
            let entry = map.entry(name.to_lowercase()).or_insert_with(|| Mixer {
                name,
                level: 0,
                muted: true,
                channels: vec![],
            });
            entry.level = entry.level.max((value * 100.).round() as u8);
            entry.muted &= mute.as_bool();
            entry.channels.push(channel);
        }
        Ok(map.into_values().collect())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn verify_after_changing_default_or_retry_partial() {
        let mut writes = Vec::new();
        assert_eq!(
            apply_output(
                || (true, false),
                |role| {
                    writes.push(role);
                    true
                }
            ),
            Applied::Partial
        );
        assert_eq!(writes, [eMultimedia]);
        assert_eq!(apply_output(|| (false, false), |_| true), Applied::Failed);
        assert_eq!(
            apply_output(|| (true, true), |_| panic!("no write expected")),
            Applied::Complete
        );
    }
}
