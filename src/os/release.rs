//! Opt-in update notification. The client only accepts public Cove release pages.
//! No feed-supplied attachment is ever opened, downloaded or executed.
use super::*;
use crate::ui::Release;
use quick_xml::{
    NsReader,
    events::Event,
    name::{Namespace, ResolveResult},
};
use std::cmp::Ordering;
use windows_sys::Win32::Networking::WinHttp::*;
pub const PAGE: &str = "https://github.com/ErenYaeger999/Cove/releases";
const TAG: &str = "https://github.com/ErenYaeger999/Cove/releases/tag/v";
const LIMIT: usize = 512 * 1024;
struct Request(*mut std::ffi::c_void);
impl Request {
    fn new(h: *mut std::ffi::c_void) -> Option<Self> {
        if h.is_null() { None } else { Some(Self(h)) }
    }
}
impl Drop for Request {
    fn drop(&mut self) {
        unsafe {
            WinHttpCloseHandle(self.0);
        }
    }
}
fn download() -> Option<Vec<u8>> {
    unsafe {
        let deadline = now() + 12000;
        let http = Request::new(WinHttpOpen(
            wide("Cove").as_ptr(),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            null(),
            null(),
            0,
        ))?;
        if WinHttpSetTimeouts(http.0, 3000, 4000, 4000, 5000) == 0 {
            return None;
        }
        let connection = Request::new(WinHttpConnect(http.0, wide("github.com").as_ptr(), 443, 0))?;
        let request = Request::new(WinHttpOpenRequest(
            connection.0,
            wide("GET").as_ptr(),
            wide("/ErenYaeger999/Cove/releases.atom").as_ptr(),
            null(),
            null(),
            null(),
            WINHTTP_FLAG_SECURE,
        ))?;
        let flags =
            WINHTTP_DISABLE_REDIRECTS | WINHTTP_DISABLE_COOKIES | WINHTTP_DISABLE_AUTHENTICATION;
        let h = request.0;
        if WinHttpSetOption(
            h,
            WINHTTP_OPTION_DISABLE_FEATURE,
            (&raw const flags).cast(),
            4,
        ) == 0
            || WinHttpSendRequest(
                h,
                wide("Accept: application/atom+xml\r\n").as_ptr(),
                u32::MAX,
                null(),
                0,
                0,
                0,
            ) == 0
            || WinHttpReceiveResponse(h, null_mut()) == 0
        {
            return None;
        }
        let mut status = 0u32;
        let mut size = 4;
        if WinHttpQueryHeaders(
            h,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            null(),
            (&raw mut status).cast(),
            &mut size,
            null_mut(),
        ) == 0
            || status != 200
        {
            return None;
        }
        let mut data = Vec::new();
        let mut buf = [0u8; 16384];
        loop {
            let mut used = 0;
            if now() > deadline
                || WinHttpReadData(h, buf.as_mut_ptr().cast(), buf.len() as u32, &mut used) == 0
                || data.len() + used as usize > LIMIT
            {
                return None;
            }
            if used == 0 {
                return Some(data);
            }
            data.extend_from_slice(&buf[..used as usize]);
        }
    }
}
fn numeric(p: &str) -> bool {
    !p.is_empty() && p.bytes().all(|n| n.is_ascii_digit())
}
fn valid(p: &str) -> bool {
    !p.is_empty() && p.bytes().all(|n| n.is_ascii_alphanumeric() || n == b'-')
}
fn leading(p: &str) -> bool {
    p.len() > 1 && p.starts_with('0')
}
struct Version<'a> {
    core: [&'a str; 3],
    pre: Vec<&'a str>,
}
impl<'a> Version<'a> {
    fn parse(s: &'a str) -> Option<Self> {
        if s.is_empty() || s.len() > 128 {
            return None;
        }
        let body = if let Some((v, b)) = s.split_once('+') {
            if !b.split('.').all(valid) {
                return None;
            }
            v
        } else {
            s
        };
        let (core, pre) = if let Some((v, p)) = body.split_once('-') {
            (v, p.split('.').collect::<Vec<_>>())
        } else {
            (body, vec![])
        };
        let core: [&str; 3] = core.split('.').collect::<Vec<_>>().try_into().ok()?;
        if core.iter().any(|p| !numeric(p) || leading(p))
            || pre.iter().any(|p| !valid(p) || numeric(p) && leading(p))
        {
            return None;
        }
        Some(Self { core, pre })
    }
    fn cmp(&self, rhs: &Self) -> Ordering {
        fn compare(a: &str, b: &str) -> Ordering {
            match (numeric(a), numeric(b)) {
                (true, true) => a.len().cmp(&b.len()).then(a.cmp(b)),
                (false, false) => a.cmp(b),
                (true, false) => Ordering::Less,
                (false, true) => Ordering::Greater,
            }
        }
        for (a, b) in self.core.iter().zip(rhs.core.iter()) {
            let c = compare(a, b);
            if !c.is_eq() {
                return c;
            }
        }
        if self.pre.is_empty() || rhs.pre.is_empty() {
            return rhs.pre.len().cmp(&self.pre.len());
        }
        for (a, b) in self.pre.iter().zip(rhs.pre.iter()) {
            let c = compare(a, b);
            if !c.is_eq() {
                return c;
            }
        }
        self.pre.len().cmp(&rhs.pre.len())
    }
}
fn select(input: &[u8], installed: &str) -> Option<Release> {
    if input.len() > LIMIT {
        return None;
    }
    let mut reader = NsReader::from_reader(input);
    reader.config_mut().expand_empty_elements = true;
    let mut depth = 0usize;
    let mut root = false;
    let mut entry = false;
    let mut found = false;
    let mut best = installed.to_string();
    Version::parse(&best)?;
    loop {
        let (ns, event) = reader.read_resolved_event().ok()?;
        let atom = ns == ResolveResult::Bound(Namespace(b"http://www.w3.org/2005/Atom"));
        match event {
            Event::Start(e) => {
                depth += 1;
                match depth {
                    1 => {
                        if root || !atom || e.local_name().as_ref() != b"feed" {
                            return None;
                        }
                        root = true;
                    }
                    2 => entry = atom && e.local_name().as_ref() == b"entry",
                    3 if atom && entry && e.local_name().as_ref() == b"link" => {
                        let mut alternate = false;
                        let mut url = String::new();
                        for a in e.attributes() {
                            let a = a.ok()?;
                            match a.key.as_ref() {
                                b"rel" => alternate = a.value.as_ref() == b"alternate",
                                b"href" => url = a.unescape_value().ok()?.to_string(),
                                _ => (),
                            }
                        }
                        if alternate
                            && let Some(s) = url.strip_prefix(TAG)
                            && let Some(version) = Version::parse(s)
                        {
                            found = true;
                            if version.cmp(&Version::parse(&best)?).is_gt() {
                                best = s.to_owned()
                            }
                        }
                    }
                    65.. => return None,
                    _ => (),
                }
            }
            Event::End(_) => depth = depth.checked_sub(1)?,
            Event::Eof => break,
            Event::DocType(_) => return None,
            Event::Text(t) if depth == 0 && !t.as_ref().iter().all(u8::is_ascii_whitespace) => {
                return None;
            }
            _ => (),
        }
    }
    if !found || depth != 0 {
        return None;
    }
    Some(if best == installed {
        Release::Current
    } else {
        Release::Available(best)
    })
}
pub fn check() -> Release {
    download()
        .and_then(|d| select(&d, env!("CARGO_PKG_VERSION")))
        .unwrap_or(Release::Failed)
}
pub fn page(release: &Release) -> String {
    if let Release::Available(v) = release
        && Version::parse(v).is_some()
    {
        format!("{TAG}{v}")
    } else {
        PAGE.to_owned()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn atom_only_direct_trusted_tags() {
        let xml = format!(
            r#"<feed xmlns="http://www.w3.org/2005/Atom"><entry>
          <link href="{TAG}0.7.0-preview.9" rel="alternate"/>
          <link rel="alternate" href="{TAG}0.7.0-preview.10"/>
          <link rel="alternate" href="{TAG}9.9.9/other"/>
          <content><link rel="alternate" href="{TAG}8.8.8"/></content>
          <link rel="alternate" href="https://invalid.invalid/v9.9.9"/>
          </entry></feed>"#
        );
        assert_eq!(
            select(xml.as_bytes(), "0.7.0-preview.2"),
            Some(Release::Available("0.7.0-preview.10".into()))
        );
        assert_eq!(select(xml.as_bytes(), "0.7.0"), Some(Release::Current));
        assert_eq!(
            select(format!("<!DOCTYPE foo>{xml}").as_bytes(), "0.0.1"),
            None
        );
        assert_eq!(
            select(xml.trim_end_matches("</feed>").as_bytes(), "0.0.1"),
            None
        );
    }
    #[test]
    fn versions_do_not_overflow_or_sort_textually() {
        let v = |s: &'static str| Version::parse(s).unwrap();
        assert!(
            v("100000000000000000000.0.0")
                .cmp(&v("99999999999999999999.0.0"))
                .is_gt()
        );
        assert!(v("1.2.3-a+1").cmp(&v("1.2.3-a+2")).is_eq());
        for s in ["1.0", "1.0.0-2.01", "1.01.0", "1.0.0+", "1.2.3-x.y/"] {
            assert!(Version::parse(s).is_none())
        }
    }
}
