
# 版本管理与发布

Cove 在 UI 目录中有独立 Git 历史。`codex/cove` 保留之前的实现，`codex/cove-rust` 开发 Rust 版。打包、测试和本地提交均不需要远端。

`Cargo.toml` 的 `package.version` 是唯一版本来源。资源编译阶段写入 EXE，界面用 `CARGO_PKG_VERSION`，打包脚本核对两者。`Cargo.lock` 固定 Rust 依赖。预览版本使用 `0.次版本.修订号-preview.序号`，发布标签前缀为 `v`。

## 本机构建

```powershell
cargo fmt --all -- --check
cargo clippy --locked --all-targets -- -D warnings
.\build.ps1 -Test -Publish -Render -Tools
.\Cove.cmd --trial
```

普通用户只需 EXE。源码构建需要 64 位 Windows Rust 工具链，MSVC 环境还需 Windows SDK，MinGW 环境可使用 `windres`。构建脚本优先找到系统 Cargo，没有时可使用已放在 `.local/rust/toolchain` 的便携工具链。修改仅在脚本进程内生效。依赖已缓存后可加 `-Offline`。

## 发布前检查

1. 从 UI 根目录核对版本、变更记录、示例图和 `git diff --check`。应用使用的壁纸或本机图标测试图应留在忽略目录。
2. 执行 `.\build.ps1 -Installer`。该选项包含测试和 ZIP 打包。仅需便携包可用 `-Package`。中文安装程序使用 Inno Setup 7 和 ChineseSimplified.isl，可通过 `COVE_ISCC` 指定编译器。打包需要 Rust 工具链的标准库版权说明。
3. 在 `.local/rust-releases/<时间>` 检查安装版、便携 ZIP 和 `SHA256SUMS.txt`。打包脚本只复制 EXE、公开文档、示例图和锁定依赖的许可，解压后核对 EXE 完整性并执行离屏自检。文档中指向源码的相对链接在对应的源码仓库中使用。
4. 在隔离的 Windows 会话上确认安装、开始菜单、覆盖安装、任务栏恢复、登录启动及卸载。便携版和安装版共享用户设置，运行另一目录的实例时，先退出再切换版本。本地构建不会自动发布、签名或运行安装程序。
## 维护与恢复

普通启动会进入引导或使用已有偏好。`--desktop`、`--preview`、`--controls` 和 `--tray` 分别用于桌面模式、窗口预览、快捷设置和托盘。`--startup` 用于登录启动。`--quit` 仅请求同路径实例安全退出，保留隐藏偏好。`--restore-taskbar` 恢复系统任务栏并关闭隐藏偏好。

| 退出码 | 维护命令结果 |
| --- | --- |
| 0 | 完成，或退出请求没有对应的运行实例 |
| 1 | 恢复未确认，需检查 Explorer 和任务栏恢复记录 |
| 2 | 参数无效 |
| 3 | 实例未响应、正在切换或不支持该请求 |
| 4 | 任务栏已恢复，偏好写入失败 |
| 5 | 任务栏恢复和偏好写入均未成功 |

在 PowerShell 中用 `(Start-Process .\Cove.exe -ArgumentList '--restore-taskbar' -Wait -PassThru).ExitCode` 等待执行并读取结果。
