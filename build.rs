//! The executable has no separate resource DLL. Windows SDK rc.exe, LLVM's
//! resource compiler and MinGW windres all accept the same include-free source.
use std::{env, fs, path::PathBuf, process::Command};
fn sdk_rc() -> Option<PathBuf> {
    let base = PathBuf::from(env::var_os("ProgramFiles(x86)")?).join(r"Windows Kits\10\bin");
    let mut tools = fs::read_dir(base)
        .ok()?
        .flatten()
        .map(|item| item.path().join(r"x64\rc.exe"))
        .filter(|p| p.is_file())
        .collect::<Vec<_>>();
    tools.sort();
    tools.pop()
}
fn main() {
    for f in [
        "src/Assets/Cove.ico",
        "src/Assets/Cove.manifest",
        "src/Assets/Cove.rc",
    ] {
        println!("cargo:rerun-if-changed={f}")
    }
    println!("cargo:rerun-if-env-changed=RC");
    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let rc = out.join("Cove.rc");
    let version = env!("CARGO_PKG_VERSION");
    let parts = version.split('-').next().unwrap().replace('.', ",");
    let source = include_str!("src/Assets/Cove.rc")
        .replace("@VERSION@", version)
        .replace("@NUMBERS@", &parts);
    fs::write(&rc, source).unwrap();
    let gnu = env::var("CARGO_CFG_TARGET_ENV").as_deref() == Ok("gnu");
    let tools = if let Some(path) = env::var_os("RC") {
        vec![PathBuf::from(path)]
    } else if gnu {
        vec![
            "windres.exe".into(),
            "x86_64-w64-mingw32-windres.exe".into(),
            "llvm-rc.exe".into(),
        ]
    } else {
        let mut tools = vec![PathBuf::from("rc.exe")];
        tools.extend(sdk_rc());
        tools.push("llvm-rc.exe".into());
        tools
    };
    for tool in tools {
        let name = tool
            .file_stem()
            .unwrap()
            .to_string_lossy()
            .to_ascii_lowercase();
        let windres = name.ends_with("windres");
        let output = out.join(if windres { "Cove.o" } else { "Cove.res" });
        let mut cmd = Command::new(&tool);
        if windres {
            cmd.args(["-J", "rc", "-O", "coff", "-i"])
                .arg(&rc)
                .arg("-o")
                .arg(&output);
        } else {
            if name == "llvm-rc" {
                cmd.arg("/no-preprocess");
            } else {
                cmd.arg("/nologo");
            }
            cmd.arg("/FO").arg(&output).arg(&rc);
        }
        match cmd.status() {
            Ok(status) if status.success() => {
                println!("cargo:rustc-link-arg-bin=Cove={}", output.display());
                return;
            }
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => continue,
            result => panic!(
                "Windows resource build failed with {}: {result:?}",
                tool.display()
            ),
        }
    }
    panic!("Install Windows SDK rc.exe, or set RC to the resource compiler for this target.")
}
