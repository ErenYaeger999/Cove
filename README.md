# Cove

一款面向 Windows 11 的桌面美化交互样机。用现有壁纸、薄顶栏和玻璃程序坞试验接近 macOS 的桌面布局，优先保证悬停手感与静置时的低占用。

**当前版本为 0.1.0-preview.2。** 运行在独立窗口里，关闭即结束。不会隐藏 Windows 任务栏、更换系统壁纸、注入 Explorer 或注册开机启动。应用图标、运行点与网络、电池等状态图形主要用于交互演示。时间和日期来自系统，普通应用仅显示模拟窗口。

## 快速体验

- 解压便携包后，进入解压目录双击 `Cove.exe`。它自带 .NET 运行时，需保留同目录文件。
- 在源码目录双击 `Cove.cmd` 可启动本机已发布版本。如果尚未发布，脚本会尝试用 .NET 10 SDK 构建。修改源码后请手动重新发布。
- 先把鼠标从「文件」慢慢划过「音乐」，观察相邻图标让位。停住后动画应收敛。点击 Dock 倒数第二个蓝紫色「设置」图标，比较通透、磨砂和纯色，在同一张壁纸上判断对比度。

| 操作 | 入口 |
| --- | --- |
| 启动台 | Dock 最左边的四格图标 |
| 打开桌面设置 | Dock 倒数第二个「设置」图标、F2 或预览区右键「桌面设置」 |
| 预览本地壁纸 | 「设置 → 壁纸 → 选择图片」、右键「更换壁纸」或 Ctrl + O |
| 恢复使用系统图片 | 「设置 → 壁纸 → 跟随系统壁纸」 |
| 修改 Windows 的实际背景 | 「Windows 背景设置」会打开系统设置，在系统页面内手动完成 |
| 调节间距、材质、悬停放大、动画与顶栏 | 「设置 → 外观」 |
| 键盘操作 | 左右方向键或 Tab 切换焦点，Enter 或空格确认，F1 显示帮助 |
| 收起或退出 | Esc 收起面板，再按一次退出。也可直接关闭窗口 |

程序启动时读取当前 Windows 静态壁纸，支持 JPEG、PNG 和 BMP，统一居中填充。手动选图只影响本次预览，读取失败会保留原图。隐藏顶栏后仍可右键换图。自定义布局、独立多屏壁纸和动态背景暂未覆盖。玻璃折射来自当前背景，样机不捕获其他应用窗口。

## 在本机测到了什么

预览版 2 在 1440 × 810 离屏画布上重复打开和关闭桌面设置，动画帧间隔的第 95 百分位从 34.65 ms 降到 8.90 ms。开合时保留文字原尺寸，平移 20 DIP 并淡入或淡出。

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
pwsh -NoProfile -File .\build.ps1 -Package
```

发布输出在 `.local/app/`，便携包与 SHA-256 在 `.local/releases/`。只有显式指定 `-Render` 才会保存五张包含当前壁纸的本地截图，放在 `.local/preview/`。请在分享截图前检查个人内容。整个 `.local/`、构建中间文件和本机 SDK 路径均不提交到 Git。

## 引用与参考

以下为设计参考与源码查阅记录，核对日期为 2026-12-12。样机自行实现交互、材质和图标绘制，没有打包三个参考项目的可执行文件、壁纸、图标或着色器。三者的作者数据均与 Cove 本机数据分开记录。

| 项目与版本 | 借鉴要点 | 关键依据 |
| --- | --- | --- |
| [Muelle v0.1.36](https://github.com/crafter-station/Muelle/releases/tag/v0.1.36) | 首要运行机制参考。空闲等待消息，动画期间推进帧，结束后请求 EcoQoS | [主循环源码](https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L104-L148) · [本地研究](docs/muelle.md) |
| [Atrium Desktop v3.2.0](https://github.com/wynter-yaxley/atrium-desktop/releases/tag/v3.2.0) | 首要视觉参考。连续圆角、局部折射、相邻图标共用变形边界与弹簧跟随 | [玻璃](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L198-L307) · [悬停](https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/hover_wave.cpp#L18-L63) · [本地研究](docs/atrium.md) |
| [MiniDock v2.9.3](https://github.com/wang01116/MiniDock/releases/tag/v2.9.3) | 次要轻量化参考。控制常驻职责，稳定时结束高频工作 | [仓库计时器示例](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L4296-L4316) · [版本差异与研究](docs/minidock.md) |

Windows 接口参考 Microsoft Learn 的 [PeekMessageW](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-peekmessagew)、[DwmFlush](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)、[线程调度与 EcoQoS](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadinformation)、[读取系统壁纸](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-systemparametersinfow)和[打开 Windows 设置](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)。
