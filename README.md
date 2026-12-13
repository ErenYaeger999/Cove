# Cove

给 Windows 11 加上玻璃 Dock、常显顶栏和快捷控制中心。沿用你的壁纸和任务栏固定项，支持多屏、窗口预览与媒体控制。

**[下载安装版 EXE](https://github.com/ErenYaeger999/Cove/releases/download/v0.5.0-preview.3/Cove-Setup-0.5.0-preview.3-win-x64.exe)**　·　[免安装 ZIP](https://github.com/ErenYaeger999/Cove/releases/download/v0.5.0-preview.3/Cove-0.5.0-preview.3-win-x64.zip)　·　[版本说明](https://github.com/ErenYaeger999/Cove/releases/tag/v0.5.0-preview.3)　·　[SHA-256](https://github.com/ErenYaeger999/Cove/releases/download/v0.5.0-preview.3/SHA256SUMS.txt)

适用于 Windows 11 x64。上方下载的是公开预览版 `0.5.0-preview.3`，已包含 .NET 运行环境，安装到当前用户，无需管理员权限。程序尚未签名，Windows 可能提示未知发布者。请确认下载来源和文件校验值。

**开发版 0.6.0-preview.1** 增加电源菜单和游戏时自动隐藏顶栏与 Dock，修复登录启动和异常关机后任务栏隐藏的问题。以下标注 0.6 的功能尚未包含在上方的公开预览版。

![Cove 的玻璃 Dock、顶栏和快捷设置示意图](docs/assets/cove-desktop.png)

## 第一次使用

1. 双击下载的 **Cove-Setup**，点「安装」。完成后 Cove 自动打开。以后可在开始菜单搜索 Cove。
2. 选「先在窗口试用」预览交互，或选「启用桌面」直接使用。首次使用默认保留壁纸和 Windows 任务栏，登录启动关闭。下次会记住选择。
3. 点 Dock **右起第二个设置图标**调整外观或切换模式。想只保留一个 Dock，右键该图标选「隐藏 Windows 任务栏」。同一菜单也能恢复任务栏或退出 Cove。

**免安装版** 需要先完整解压 ZIP，再双击文件夹里的 `Cove.exe`。请保留同目录文件。安装版和免安装版共用设置，同一登录会话只运行一个实例。再次启动会打开现有实例的设置。

**更新和卸载**　安装版可直接运行新版安装程序。若在用便携版，先退出再切换。卸载时进入 Windows「设置 → 应用 → 安装的应用」，找到 Cove 并选择「卸载」。卸载会清理本安装目录对应的登录启动项，保留个人配置。便携版请先关闭登录启动、退出程序，再删除解压目录。

## 托盘菜单与版本更新

- **托盘右键**　右键后台应用或顶栏固定图标，优先打开应用原生菜单。「后台应用」面板会保持展开，关掉菜单后可在当前页继续操作其他图标。应用未显示菜单时，Cove 会尝试提供固定、单击和重试等操作。也可按住 Ctrl 右键直接打开 Cove 菜单，或聚焦图标后按 Shift + F10。右键面板空白处或顶栏箭头可刷新图标、管理固定项。
- **检查更新**　进入「桌面设置 → 更新」，或右键 Dock 设置图标选「检查更新」。自动检查默认关闭，开启时立即查询，以后在启动约 30 秒后和持续运行期间每 24 小时查询一次。发现新版时，Dock 设置图标和更新标签会显示蓝点。点「查看新版」打开对应的 GitHub 发布页，自行选择安装版或便携版。
- 更新检查仅读取 [GitHub 公开发布列表](https://github.com/ErenYaeger999/Cove/releases.atom)，包含预览版。无需登录，不上传本机应用列表、壁纸或配置，不会自动下载或安装程序。

## 桌面手势

打开 **Dock 设置 → 手势** 即可分别开启下面两项。两项默认关闭，只在独立桌面模式、显示 Cove 的屏幕上响应。

- **点击空白处显示桌面**　单击桌面空白处，由 Windows 收起当前虚拟桌面上各屏幕的窗口。再次单击可还原。点击图标、拖动框选、按住修饰键或关闭 Cove 菜单时不会触发。若第三方桌面接管了点击，Cove 可能无法识别空白处。
- **右上角打开任务视图**　将鼠标移到当前屏幕的右上角并停留约 0.3 秒，进入 Windows 任务视图。点击窗口切换，按 Esc 退出。指针离开角落后可再次触发。全屏、拖动和打开其他 Cove 面板期间暂停。

可以在「手势」页直接试用。Cove 分别发送系统快捷键 Win + D 和 Win + Tab。若系统策略禁用了这些快捷键，或当前程序以更高权限运行，手势可能无效。

## 使用提示

- 固定的后台应用都已退出时，仍可右键顶栏箭头选择「取消全部固定」，腾出固定名额。
- 应用图标缺失时，右键 Dock 空白处选择「刷新应用列表」。Windows Terminal、PowerShell 和命令提示符等不接受文档拖放，仍可通过中键打开新实例。
- 如果音频菜单中「系统」和「媒体」标在不同设备上，重新选择目标设备即可重试。通信设备保持原设置。

## 常用操作

| 操作 | 交互 |
| --- | --- |
| Dock 显隐 | 默认常显，距底边 6 DIP。打开「桌面 → 自动隐藏 Dock」后，把指针停在工作区底边即可唤出。Windows 任务栏常驻时停在它的上沿。全屏时禁止边缘唤出 |
| 电源与锁屏（0.6） | 点击 Dock 最左侧的 **Windows 图标** 直接打开，也可从顶栏左上角 **Cove ▾** 或托盘菜单进入。锁屏、睡眠和休眠直接执行，注销、重新启动和关机会先确认。不可用的睡眠状态显示为灰色 |
| 设置和退出 | 单击 Dock 右起第二枚蓝紫色图标或 Cove 托盘图标。在「桌面」页切换窗口与桌面模式、多屏、自动隐藏、登录启动和隐藏 Windows 任务栏。右键 Dock 设置图标可直接恢复系统任务栏 |
| 窗口与分组 | 悬停约 350 毫秒预览，点卡片切换窗口，点卡片右上角的「×」只关闭该窗口。再点前台单窗口应用可最小化。中键请求再开实例 |
| 应用右键菜单 | 点应用名启动应用。可固定到 Dock、取消固定、切换或关闭窗口。选「显示更多选项」或按 Shift + 右键打开 Windows 原生菜单。键盘选中 Dock 应用后可按 Shift + F10 打开应用菜单 |
| 排序、合并、文件 | 把应用拖到另一个图标松手调整顺序，停留约 520 毫秒后松手成组。右键可解散或恢复系统顺序。把文件拖到支持的应用图标，可交由该应用打开 |
| 顶栏媒体 | 在顶栏右侧、输入法图标左边直接切歌、播放或暂停。悬停标题查看曲名与艺人，单击打开快捷设置。不支持的按键置灰，Windows 无当前媒体会话时只显示「媒体」入口 |
| 顶栏常显 | 开启「显示顶部状态栏」后，鼠标移入、窗口贴顶或最大化都不会收起顶栏。空白处可直接点到下层窗口。按钮挡住标签页时，按住 Shift 移入顶栏即可穿透点击。普通应用全屏时保留顶栏，收起 Dock。独占全屏和其他置顶窗口可能遮住顶栏 |
| 游戏时自动隐藏（0.6） | 全屏或无边框全屏游戏会停用所在屏幕的顶栏、Dock、弹出面板和右上角触发角。支持 SDL 游戏和常见模拟器。切到副屏时游戏屏仍保持隐藏，切回普通应用后恢复原设置。Windows 已登记的前台窗口化游戏也会触发，英雄联盟大厅和选英雄界面除外。部分未登记的游戏可能无法识别 |
| 后台应用 | 隐藏 Windows 任务栏后，点顶栏右侧媒体和输入法之间的箭头，或右键 Dock 设置图标选「后台应用」。悬停查看状态，单击、双击、中键和右键交给原应用。点图钉或 Alt + 单击可固定到顶栏，最多 3 个。拖动排序，滚轮翻页 |
| 快捷设置 | 单击右上角状态图标。可选输出设备、单独调节应用音量和静音、调节当前屏幕亮度、控制当前媒体。用「编辑」从十个入口中选四个，选中已在别处的入口会交换位置 |
| 外观和壁纸 | 「外观」切换液态、磨砂、纯色。关闭过渡动画可停用随动反光。「壁纸」页可手动选择图片、恢复跟随系统，或进入 Windows 背景设置 |
| 键盘 | Cove 获焦时，F2 设置、F3 快捷设置、F5 刷新、Ctrl + O 选图。Tab 或方向键移动焦点，回车确认，Esc 收起。没有注册全局搜索热键 |

**调节音量、默认输出、媒体和亮度会实际生效。** 网络连接、蓝牙配对与断开通过系统界面完成。设备电量仅在驱动提供可读数据时显示。默认音频切换依赖 Windows 非公开的 IPolicyConfig 接口，失败时保留声音设置入口。外屏亮度依赖硬件与 DDC/CI 支持。

独立桌面下，Dock 和面板透出实际下层窗口。Windows「设置 → 个性化 → 颜色 → 透明效果」开启且系统允许时，使用系统合成的实时模糊。关闭时使用较浓的半透明底，复杂文字背景可选「磨砂」或「纯色」。Cove 不改系统透明设置，不截取窗口内容。手选壁纸用于窗口预览、设置页缩略图与顶栏字色，不替换系统壁纸。

个人配置保存在 `%LOCALAPPDATA%\Cove\`，含所选壁纸路径、外观、Dock 固定项与排序、快捷按钮布局。窗口缩略图由 DWM 按需显示，不保存缩略图。

**Dock 固定项** 默认跟随 Windows 任务栏。菜单里的「固定到 Dock」和「从 Dock 取消固定」只影响 Cove。取消固定后，运行中的应用仍会显示到窗口关闭。要找回不再显示的系统固定项，可右键 Dock 设置图标，选「恢复在 Dock 隐藏的系统固定项」。

**最近与常用** 仅在 Windows 提供可用记录时显示，最多列出 4 个本地文档或媒体文件，Cove 不保存历史。应用自定义任务和用户在跳转列表里固定的文档不会同步。「显示更多选项」打开对应快捷方式、程序或已注册应用的系统菜单，具体操作由 Windows 提供。

**多个账号或配置**　同一程序的不同窗口可能共享图标。无法可靠判断归属时，请逐个切换或关闭窗口。无法保留配置参数的入口会限制拖放文件、打开最近文件或启动新实例。

**只显示 Cove 的 Dock** 时，右键 Dock 的设置图标，选「隐藏 Windows 任务栏」。这个偏好会保存。Windows 任务栏和系统托盘会一起收起。可在同一菜单选「恢复 Windows 任务栏」，也可从程序目录运行 `Cove.exe --restore-taskbar`。切换到窗口预览或退出时会尝试恢复之前的系统状态。只有开启隐藏时才需要额外的守护进程。若两个进程同时终止，可用上述恢复命令处理。

**登录与恢复（0.6）**　开启「登录后启动 Cove」后，可在 Windows「设置 → 应用 → 启动」检查 Cove。登录时，Cove 等待资源管理器就绪，在各屏画面显示后才接管系统任务栏。只隐藏本次会话的窗口，保留 Windows 原有的自动隐藏设置。如果系统仍为原任务栏预留空间，常显 Dock 会复用这部分空间，自动隐藏 Dock 时最大化窗口下方可能仍留有一条空白。

**托盘兼容性**　Cove 会在任务栏隐藏稳定后请求应用重新登记图标。可以用 `Cove.exe --tray` 打开面板，右键顶栏箭头可刷新或取消全部固定。部分先启动、以管理员权限运行或未重新登记的应用可能缺失或不响应，可右键顶栏箭头选择「刷新托盘图标」。各屏幕共用 `tray.json` 中的固定项和顺序，图标和状态文字仅在内存中使用。

### 如果系统任务栏没有恢复

安装版按 **Win + R**，粘贴以下命令并回车。便携版请从解压目录执行 `Cove.exe --restore-taskbar`。

```text
"%LOCALAPPDATA%\Programs\Cove\Cove.exe" --restore-taskbar
```

等 Windows 资源管理器正常运行后再重试。如仍未恢复，请保留 `%LOCALAPPDATA%\Cove\taskbar-*.json` 恢复记录。命令行退出码详见[维护与恢复](docs/versioning.md#维护与恢复)。

## 在本机测到了什么

0.3.0-preview.5 在本机两块 2560 × 1440 屏幕、125% 缩放下测量，顶栏和 Dock 常显，原任务栏隐藏，系统透明效果开启。累计采样 180 秒，主程序和守护进程合计平均私有工作集 **92.26 MiB**，平均占整机 CPU **0.116%**。不含桌面合成进程，无法单独测出 Cove 的 GPU 占用。详见[双屏实测、媒体重绘和动画对比](docs/performance.md)。显示器数量、应用和系统事件都会影响结果。

## 项目文档

- [视觉与交互设计](docs/design.md) 记录尺寸、折射轮廓、悬停让位与壁纸交互。
- [架构与演进](docs/architecture.md) 说明线程、消息流、缓存所有权及后续真实桌面接入方案。
- [版本管理与发布](docs/versioning.md) 和[变更记录](CHANGELOG.md) 追踪每个可复现的版本。

## 从源码构建

需要 Windows 11 x64、.NET 10 SDK。建议使用 64 位 PowerShell 7，基准测试和打包脚本使用 PowerShell 7。SDK 可通过环境变量 `COVE_DOTNET` 指向 `dotnet.exe`，也可在本机 `.local/sdk.txt` 写入其绝对路径。未设置时使用 PATH。构建会按锁文件还原依赖。使用 Windows SDK 10.0.19041.0 目标以接入 WinRT 媒体和设备信息。

```powershell
pwsh -NoProfile -File .\build.ps1 -Test -Publish
.\Cove.cmd

# 可单独运行的验证与打包命令
pwsh -NoProfile -File .\build.ps1 -Render
pwsh -NoProfile -File .\tools\Benchmark.ps1
pwsh -NoProfile -STA -File .\tools\Measure-Glass.ps1 -AssemblyPath .\.local\app\Cove.dll
pwsh -NoProfile -File .\build.ps1 -Package
pwsh -NoProfile -File .\build.ps1 -Installer
```

生成安装包还需要 [Inno Setup 7](https://jrsoftware.org/isinfo.php) 和其简体中文语言文件。可用环境变量 `COVE_ISCC` 指向 `ISCC.exe`。`-Installer` 会同时生成安装程序、便携包和校验清单。只构建便携包时用 `-Package`。

发布输出在 `.local/app/`，便携包与 SHA-256 在 `.local/releases/`。只有显式指定 `-Render` 才会保存九张包含当前壁纸、应用图标和本机状态的本地截图，放在 `.local/preview/`。请在分享截图前检查个人内容。整个 `.local/`、构建中间文件和本机 SDK 路径均不提交到 Git。

## 引用与参考

应用菜单参考 Microsoft 的 [Jump List 最近和常用项目](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iapplicationdocumentlists)和 [Shell 上下文菜单](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-icontextmenu)。

顶栏及 Dock 占位参考 [Windows AppBar 规范](https://learn.microsoft.com/en-us/windows/win32/shell/application-desktop-toolbars)、[Muelle 分边预留](https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/appbar.rs#L79-L139)与[自动隐藏处理](https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/rendering.rs#L527-L542)。桌面玻璃参考 [YASB 的独立背景层](https://github.com/amnweb/yasb/blob/main/src/core/utils/win32/composition.py#L224-L283)、[Windows 背景画刷](https://learn.microsoft.com/en-us/uwp/api/windows.ui.composition.compositor.createhostbackdropbrush)和[系统透明效果检测](https://learn.microsoft.com/en-us/uwp/api/windows.ui.viewmanagement.uisettings.advancedeffectsenabled)。

托盘和工作区的配合参考 [StartDX 的窗口顺序处理](https://github.com/vampyer/StartDX/blob/b21b4ef0b5d140b7ad77ea546be1a34be36e0fb0/src/StartDX.Dock/Services/ShellTrayHost.cs#L154-L176)、[ManagedShell 对占位消息的说明](https://github.com/cairoshell/ManagedShell/blob/6c1586d8e9316f886778f6458e28373facbcf2d1/src/ManagedShell.AppBar/AppBarManager.cs#L77-L103)和 [YASB 的换屏问题记录](https://github.com/amnweb/yasb/issues/691)。

托盘设计参考 [YASB 的折叠网格](https://github.com/amnweb/yasb/wiki/%28Widget%29-Systray)、[Seelen UI 的独立图钉和鼠标操作](https://github.com/eythaann/Seelen-UI/blob/v2.8.12/src/ui/svelte/system-tray/TrayEntry.svelte)。通知区域的消息处理参考 [Zebar systray-util](https://github.com/glzr-io/zebar/blob/main/crates/systray-util/README.md)、[ManagedShell TrayService](https://github.com/cairoshell/ManagedShell/blob/master/src/ManagedShell.WindowsTray/TrayService.cs) 和 [Microsoft 的图标回调文档](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-notifyicondataw)。

以下为设计参考与源码查阅记录，核对日期为 2026-12-12。样机自行实现交互、材质和图标绘制，没有打包三个参考项目的可执行文件、壁纸、图标或着色器。三者的作者数据均与 Cove 本机数据分开记录。

| 项目与版本 | 借鉴要点 | 关键依据 |
| --- | --- | --- |
| [Muelle v0.1.36](https://github.com/crafter-station/Muelle/releases/tag/v0.1.36) | 首要运行机制参考。空闲等待消息，动画期间推进帧，结束后请求 EcoQoS | [主循环源码](https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L104-L148) · [本地研究](docs/muelle.md) |
| [Atrium Desktop v3.2.0](https://github.com/wynter-yaxley/atrium-desktop/releases/tag/v3.2.0) | 首要视觉参考。连续圆角、局部折射、相邻图标共用变形边界与弹簧跟随 | [玻璃](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L198-L307) · [悬停](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/hover_wave.cpp#L18-L63) · [本地研究](docs/atrium.md) |
| [MiniDock v2.9.3](https://github.com/wang01116/MiniDock/releases/tag/v2.9.3) | 次要轻量化参考。控制常驻职责，稳定时结束高频工作 | [仓库计时器示例](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L4296-L4316) · [版本差异与研究](docs/minidock.md) |

手势参考 Apple 的[点按墙纸显示桌面](https://support.apple.com/zh-cn/guide/mac-pro/apd2345fc25d/2025/mac/26)、[触发角设置](https://support.apple.com/zh-sg/guide/mac-help/mchlp1119/mac)和 [WinXCorners](https://github.com/vhanla/winxcorners)。Windows 实现参考 [Raw Input 注册](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerrawinputdevices)、[MSAA 命中检测](https://learn.microsoft.com/en-us/windows/win32/api/oleacc/nf-oleacc-accessibleobjectfrompoint)、[SendInput](https://learn.microsoft.com/zh-cn/windows/win32/api/winuser/nf-winuser-sendinput) 与 [Windows 系统快捷键](https://support.microsoft.com/zh-cn/windows/hardware/input-devices/windows-keyboard-tips-and-tricks)。

交互参考 [macOS Dock 的应用菜单](https://support.apple.com/en-mt/guide/mac-help/mh35859/mac)、[Windows 快速设置与任务栏](https://support.microsoft.com/en-us/windows/experience/personalization/customize-the-taskbar-in-windows)和 [Windows 任务栏键盘操作](https://support.microsoft.com/en-us/accessibility/windows/keyboard-shortcuts-in-windows)。应用分组、图标和事件实现参考 [AppUserModelID](https://learn.microsoft.com/en-us/windows/win32/shell/appids)、[IShellItemImageFactory](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishellitemimagefactory-getimage) 和 [SetWinEventHook](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)。

Windows 接口参考 Microsoft Learn 的 [DwmFlush](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)、[线程调度与 EcoQoS](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadinformation)、[读取系统壁纸](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfow)和[打开 Windows 设置](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)。

登录和电源操作参考 Microsoft 的 [Windows 启动应用](https://support.microsoft.com/en-us/windows/configure-startup-applications-in-windows-115a420a-0bff-4a6f-90e0-1934c844e473)、[电源能力](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_power_capabilities)、[睡眠与休眠](https://learn.microsoft.com/en-us/windows/win32/api/powrprof/nf-powrprof-setsuspendstate)和[注销、重启与关机](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-exitwindowsex)。

游戏识别参考 Microsoft 的 [Windows 通知状态](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-query_user_notification_state)和 [OBS 自动捕获插件对 GameConfigStore 的说明](https://github.com/LukeOkk/obs-win-game-auto-capture)。全屏切换参考 [Windows 全屏通知](https://learn.microsoft.com/en-us/windows/win32/shell/abn-fullscreenapp)、[YASB 的全屏事件处理](https://github.com/amnweb/yasb/blob/db24b6dd1aa7bae4166223128190cd80e52a92eb/src/core/bar/appbar.py#L86-L99)与 [ManagedShell 的多屏焦点判断](https://github.com/cairoshell/ManagedShell/blob/6c1586d8e9316f886778f6458e28373facbcf2d1/src/ManagedShell.AppBar/FullScreenHelper.cs#L103-L159)。

桌面层和控制中心参考 Microsoft 的 [窗口显示控制](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-showwindowasync)、[分层窗口与透明区域](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features#layered-windows)、[局部更新](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-updatelayeredwindowinfo)、[任务栏自动隐藏](https://learn.microsoft.com/en-us/windows/win32/shell/abm-setstate)、[DWM 窗口缩略图](https://learn.microsoft.com/en-us/windows/win32/dwm/thumbnail-ovw)、[显示器亮度](https://learn.microsoft.com/en-us/windows/win32/api/highlevelmonitorconfigurationapi/nf-highlevelmonitorconfigurationapi-getmonitorbrightness)和[媒体会话](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager)。交互参考 [Seelen UI 窗口预览](https://github.com/eythaann/Seelen-UI/releases/tag/v2.8.11)、[YASB 音量组件](https://github.com/amnweb/yasb/blob/v2.0.9/docs/widgets/%28Widget%29-Volume.md)与 [Atrium 的玻璃错位反馈](https://github.com/wynter-yaxley/atrium-desktop/issues/385)。蓝牙驱动电量键参考 [windows-taskbar-battery](https://github.com/renanleonel/windows-taskbar-battery)。
