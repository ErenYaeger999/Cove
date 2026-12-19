use super::*;
use windows_sys::Win32::{
    Security::*,
    System::{Power::*, Shutdown::*},
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Power {
    Lock,
    Sleep,
    Hibernate,
    Restart,
    Shutdown,
    SignOut,
}
impl Power {
    pub fn label(self) -> &'static str {
        match self {
            Self::Lock => "锁定",
            Self::Sleep => "睡眠",
            Self::Hibernate => "休眠",
            Self::Restart => "重新启动",
            Self::Shutdown => "关机",
            Self::SignOut => "注销",
        }
    }
    fn allows(self, c: &SYSTEM_POWER_CAPABILITIES) -> bool {
        match self {
            Self::Sleep => c.AoAc || c.SystemS1 || c.SystemS2 || c.SystemS3,
            Self::Hibernate => c.SystemS4 && c.HiberFilePresent && c.HiberFileType == 2,
            _ => true,
        }
    }
    pub fn available(self) -> bool {
        let mut c = SYSTEM_POWER_CAPABILITIES::default();
        !matches!(self, Self::Sleep | Self::Hibernate)
            || unsafe { GetPwrCapabilities(&mut c) } && self.allows(&c)
    }
    pub fn execute(self, owner: HWND) {
        if matches!(self, Self::Shutdown | Self::Restart | Self::SignOut)
            && !confirm(
                owner,
                &format!("确定要{}吗？请先保存所有工作。", self.label()),
            )
        {
            return;
        }
        if !self.available() {
            message(owner, "Windows 当前不支持此电源操作。");
            return;
        }
        let _privilege = if !matches!(self, Self::Lock | Self::SignOut) {
            let Some(p) = Privilege::enable() else {
                message(owner, "Windows 未授予执行此电源操作的权限。");
                return;
            };
            Some(p)
        } else {
            None
        };
        let ok = unsafe {
            match self {
                Self::Lock => LockWorkStation() != 0,
                Self::Sleep | Self::Hibernate => {
                    SetSuspendState(self == Self::Hibernate, false, false)
                }
                _ => {
                    ExitWindowsEx(
                        match self {
                            Self::Restart => EWX_REBOOT,
                            Self::Shutdown => EWX_POWEROFF,
                            _ => EWX_LOGOFF,
                        },
                        SHTDN_REASON_FLAG_PLANNED,
                    ) != 0
                }
            }
        };
        drop(_privilege);
        if !ok {
            message(owner, "Windows 未能执行此电源操作。")
        }
    }
}
struct Privilege {
    token: Handle,
    previous: TOKEN_PRIVILEGES,
}
impl Privilege {
    fn enable() -> Option<Self> {
        let mut token = null_mut();
        unsafe {
            if OpenProcessToken(
                GetCurrentProcess(),
                TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
                &mut token,
            ) == 0
            {
                return None;
            }
            let mut this = Self {
                token: Handle::new(token)?,
                previous: TOKEN_PRIVILEGES::default(),
            };
            let mut p = TOKEN_PRIVILEGES {
                PrivilegeCount: 1,
                ..Default::default()
            };
            if LookupPrivilegeValueW(null(), SE_SHUTDOWN_NAME, &mut p.Privileges[0].Luid) == 0 {
                return None;
            }
            p.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
            let mut used = 0;
            if AdjustTokenPrivileges(
                this.token.0,
                0,
                &p,
                size_of::<TOKEN_PRIVILEGES>() as u32,
                &mut this.previous,
                &mut used,
            ) == 0
                || GetLastError() != ERROR_SUCCESS
            {
                return None;
            }
            Some(this)
        }
    }
}
impl Drop for Privilege {
    fn drop(&mut self) {
        if self.previous.PrivilegeCount != 0 {
            unsafe {
                AdjustTokenPrivileges(self.token.0, 0, &self.previous, 0, null_mut(), null_mut());
            }
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn modern_standby_and_reduced_hiberfile() {
        let mut c = SYSTEM_POWER_CAPABILITIES {
            AoAc: true,
            SystemS4: true,
            HiberFilePresent: true,
            HiberFileType: 1,
            ..Default::default()
        };
        assert!(Power::Sleep.allows(&c));
        assert!(!Power::Hibernate.allows(&c));
        c.HiberFileType = 2;
        assert!(Power::Hibernate.allows(&c));
    }
}
