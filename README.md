# Cove

一款面向 Windows 11 的桌面美化交互样机。用现有壁纸、薄顶栏和玻璃程序坞试验接近 macOS 的桌面布局，优先保证悬停手感与静置时的低占用。

**当前版本为 0.2.0-preview.2。** Cove 在独立窗口中运行，读取真实固定项和已打开的应用。保留系统任务栏，不注入 Explorer，不注册开机启动。**点击应用、切换窗口、操作音量和静音会在 Windows 中实际生效**。外观和壁纸选择只在本次预览中生效。

## 快速体验

- 解压便携包，进入解压目录双击 `Cove.exe`。自带 .NET 运行时，需保留同目录文件。在源码目录可双击 `Cove.cmd` 启动本机已发布版本，源码改动后请重新发布。
- 底部从左到右排列启动台、当前用户固定的任务栏应用、其他已打开的应用、Cove 设置和回收站。应用图标在后台加载。小点表示有窗口，横线表示当前前台应用。启动台展示同一份列表，可翻页查看。
- 顶栏显示键盘语言、电源、声音、网络和日期。输入语言无法区分输入法内部的中英文模式。网络状态反映本地连接，VPN 和虚拟网卡可能影响分类。
- 按 F3 展开快捷设置，沿面板边缘移动鼠标，观察壁纸纹理的弯折和随指针移动的高光。也可用 `Cove.exe --controls` 直接打开这个视图。

| 操作 | 交互 |
| --- | --- |
| 启动或切换应用 | 单击固定图标启动，没有在运行的应用才走启动路径。已有一个窗口则还原并激活，有多个则展开窗口列表 |
| 切换指定窗口或再次启动 | 右键应用图标。Shift + 单击固定图标也会再次请求启动，单实例应用可能只激活原窗口 |
| 刷新固定项 | F5 或预览空白区右键「刷新应用列表」。通常系统事件会自动同步 |
| 桌面设置 | F2、Dock 倒数第二个蓝紫色调节图标或预览区右键「桌面设置」 |
| 玻璃材质 | 「桌面设置 → 外观」可选液态、磨砂或纯色。默认液态模式下，关闭「过渡动画」可保留折射并停用随动高光 |
| 手动换壁纸 | 「桌面设置 → 壁纸」、预览区右键「更换壁纸」或 Ctrl + O。「跟随系统壁纸」恢复当前系统背景。「Windows 背景设置」打开系统页面 |
| 快捷设置 | 单击右上角网络、声音、电源、输入语言，或按 F3。点击面板中的条目或右键对应的顶栏图标进入 Windows 设置 |
| 调整系统音量 | 拖动音量条、单击加减或静音，或把指针放在声音图标上滚动滚轮 |
| 日历 | 单击右上角时间 |
| 键盘 | 左右方向键或 Tab 移动焦点，Enter 或空格确认，F1 帮助，Esc 收起或退出 |

程序启动时读取 Windows 当前静态壁纸，支持 JPEG、PNG 和 BMP，统一居中填充。玻璃来自当前背景，不捕获其他应用窗口。任务栏顺序依赖 Explorer 的内部数据，格式未知时回退到当前用户的固定快捷方式，可能遗漏商店应用或顺序。部分应用的自定义窗口、多配置文件和跨桌面分组可能与任务栏不同。只有打开多窗口菜单时才读取相应的窗口标题，不记录或上传。

## 在本机测到了什么

0.2.0-preview.2 默认开启液态玻璃。在本机 1440 × 810、125% 缩放下，接入真实应用与系统通知的 20 秒离屏静置平均私有工作集 **30.92 MiB**，平均整机 CPU **0.020%**，没有连续动画步。用固定图标模拟连续划过 Dock 12 秒，平均私有工作集 **31.87 MiB**，平均整机 CPU **0.156%**。两场景的内容不同，均未计入桌面合成，GPU 无有效样本。详见[同壁纸的材质与面板绘制对照](docs/performance.md)。

0.1.0-preview.2 在 1440 × 810 离屏画布上重复打开和关闭桌面设置，动画帧间隔的第 95 百分位从 34.65 ms 降到 8.90 ms。开合时保留文字原尺寸，平移 20 DIP 并淡入或淡出。

以下为 **预览版 1 的资源基线**。Windows 11 23H2，20 个逻辑处理器，1440 × 810 的 125% 离屏画布，单次采样均值如下。**实际桌面呈现和 DWM 成本未计入，GPU 无有效样本。**

| 场景 | 私有工作集 | 私有提交量 | 整机 CPU |
| --- | ---: | ---: | ---: |
| 静置 60 秒 | 19.98 MiB | 24.61 MiB | 计时器未测出增量 |
| 连续滑过 Dock 20 秒 | 26.06 MiB | 30.70 MiB | 0.176% |

完整静置探针中没有动画步，仍有首帧和时钟绘制。连续运动时动画步间隔 P95 为 8.35 ms。详见[性能记录、限制和复现方法](docs/performance.md)，这些数据不能直接与各参考项目的宣传值对比。

## 项目文档

- [视觉与交互设计](docs/design.md) 记录尺寸、折射轮廓、悬停让位与壁纸交互。
- [架构与演进](docs/architecture.md) 说明线程、消息流、缓存所有权及后续真实桌面接入方案。
- [版本管理与发布](docs/versioning.md) 和[变更记录](CHANGELOG.md) 追踪每个可复现的版本。

## 从源码构建

需要 Windows 11 x64、.NET 10 SDK。建议使用 64 位 PowerShell 7，基准测试和打包脚本使用 PowerShell 7。SDK 可通过环境变量 `COVE_DOTNET` 指向 `dotnet.exe`，也可在本机 `.local/sdk.txt` 写入其绝对路径。未设置时使用 PATH。构建会按锁文件还原依赖。

```powershell
pwsh -NoProfile -File .\build.ps1 -Test -Publish
.\Cove.cmd

# 可单独运行的验证与打包命令
pwsh -NoProfile -File .\build.ps1 -Render
pwsh -NoProfile -File .\tools\Benchmark.ps1
pwsh -NoProfile -STA -File .\tools\Measure-Glass.ps1 -AssemblyPath .\.local\app\Cove.dll
pwsh -NoProfile -File .\build.ps1 -Package
```

发布输出在 `.local/app/`，便携包与 SHA-256 在 `.local/releases/`。只有显式指定 `-Render` 才会保存八张包含当前壁纸、应用图标和本机状态的本地截图，放在 `.local/preview/`。请在分享截图前检查个人内容。整个 `.local/`、构建中间文件和本机 SDK 路径均不提交到 Git。

## 引用与参考

以下为设计参考与源码查阅记录，核对日期为 2026-12-12。样机自行实现交互、材质和图标绘制，没有打包三个参考项目的可执行文件、壁纸、图标或着色器。三者的作者数据均与 Cove 本机数据分开记录。

| 项目与版本 | 借鉴要点 | 关键依据 |
| --- | --- | --- |
| [Muelle v0.1.36](https://github.com/crafter-station/Muelle/releases/tag/v0.1.36) | 首要运行机制参考。空闲等待消息，动画期间推进帧，结束后请求 EcoQoS | [主循环源码](https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L104-L148) · [本地研究](docs/muelle.md) |
| [Atrium Desktop v3.2.0](https://github.com/wynter-yaxley/atrium-desktop/releases/tag/v3.2.0) | 首要视觉参考。连续圆角、局部折射、相邻图标共用变形边界与弹簧跟随 | [玻璃](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L198-L307) · [悬停](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/hover_wave.cpp#L18-L63) · [本地研究](docs/atrium.md) |
| [MiniDock v2.9.3](https://github.com/wang01116/MiniDock/releases/tag/v2.9.3) | 次要轻量化参考。控制常驻职责，稳定时结束高频工作 | [仓库计时器示例](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L4296-L4316) · [版本差异与研究](docs/minidock.md) |

交互参考 [macOS Dock 的应用菜单](https://support.apple.com/en-mt/guide/mac-help/mh35859/mac)、[Windows 快速设置与任务栏](https://support.microsoft.com/en-us/windows/experience/personalization/customize-the-taskbar-in-windows)和 [Windows 任务栏键盘操作](https://support.microsoft.com/en-us/accessibility/windows/keyboard-shortcuts-in-windows)。应用分组、图标和事件实现参考 [AppUserModelID](https://learn.microsoft.com/en-us/windows/win32/shell/appids)、[IShellItemImageFactory](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishellitemimagefactory-getimage) 和 [SetWinEventHook](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)。

Windows 接口参考 Microsoft Learn 的 [PeekMessageW](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-peekmessagew)、[DwmFlush](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)、[线程调度与 EcoQoS](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadinformation)、[读取系统壁纸](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfow)和[打开 Windows 设置](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)。
