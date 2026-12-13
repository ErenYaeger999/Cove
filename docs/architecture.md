# Cove 架构与设计决策

当前基线为 [`0.6.0-preview.1`](../Directory.Build.props)，面向 Windows 11 x64。独立桌面模式将程序坞和顶栏绘制到每个目标显示器的透明窗口，窗口预览模式保留带壁纸的普通窗口。两种模式共用应用分组、系统状态、交互与玻璃轮廓。Windows 仍管理原任务栏和固定项。

## 安装和启动

[安装程序](../tools/Cove.iss) 将自包含发布目录部署到当前用户的 Programs 目录，创建开始菜单快捷方式。交互安装完成后无参数启动。拿到单实例互斥锁后，[FirstRun](../src/Host/FirstRun.cs) 只在无参数且没有 desktop.json 时询问桌面模式，取消会直接退出，已有配置或指定启动参数时跳过。

[SessionControl](../src/Host/SessionControl.cs) 用限定当前用户和登录会话的命名管道处理维护请求。恢复命令等待结果，升级或卸载的退出请求还会双向校验进程的可执行文件路径、等待主进程退出并检查恢复记录。其他目录中的便携版继续运行。安装器确认当前会话没有实例、守护进程和恢复记录时，跳过旧程序的退出命令，允许修复旧程序文件损坏的安装。

## 代码边界

```mermaid
flowchart TD
    Entry["Program 入口"] --> Session["DesktopSession / 托盘与配置"]
    Session --> Host["PreviewWindow / 每屏一个宿主"]
    Session --> Lease["TaskbarLease / 临时隐藏与恢复进程"]
    Session --> Edges["EdgeReservations / 各屏 AppBar"]
    Host --> Blur["DesktopBackdrop / 系统背景模糊"]
    Host --> Surface["DesktopSurface / 透明桌面层"]
    Entry --> Tests["Diagnostics / 离屏测量与回归测试"]
    Tests --> Host
    Host --> Source["Platform / WallpaperSession + Wallpaper"]
    Events["WinEvent / Taskband / 快捷方式通知"] --> Feed["DesktopFeed / 后台 STA"]
    Feed --> Group["TaskbarPins + RunningApps → DockModel"]
    Group --> Extract["AppArtwork / 提取新增图标"]
    Extract -->|分组与新增图标| Host
    Host <--> Status["SystemStatus / 网络、电源、键盘与 Core Audio"]
    Host <--> Quick["QuickControls / 输出设备、混音、蓝牙、亮度"]
    Host <--> Media["MediaControls / 顶栏与控制中心共享当前媒体会话"]
    Media <--> LocalMedia["LocalMedia / Windows 媒体通知与控制"]
    Host --> Cards["DockPreview / DWM 窗口缩略图"]
    Host --> Clock["Platform / FrameDriver"]
    Clock -->|动画步进| Host
    Host --> Scene["Rendering / Scene + Panels + AppDock + ControlCenter"]
    Source -->|已解码的不透明位图| Scene
    Scene --> Model["Core / Interaction + Spring + PanelMotion"]
    Scene --> Art["内置图标与应用图标缓存"]
    Scene --> Glass["Glass + LiquidGlass / 材质与阴影"]
    Scene --> Reflections["Reflections / 指针高光"]
```

| 位置 | 职责 | 边界 |
| --- | --- | --- |
| [Program](../src/Program.cs) | 桌面会话、恢复进程、测试、快照与测量入口 | 只有显式命令才写快照和性能报告 |
| [Core](../src/Core) | 应用分组、排列、设置、命中与动画状态 | 桌面选项和程序坞排列各自持久化，交互模型不持有位图 |
| [Host](../src/Host) | 托盘、显示器生命周期、窗口、输入、桌面命令与预览卡片 | 将后台结果交给 UI 线程，每个场景一次显示一个主面板 |
| [Platform](../src/Platform) | 窗口与固定项发现、系统控制、分层窗口、帧调度和壁纸解码 | 封装 Win32、Shell、DWM 和设备接口 |
| [Rendering](../src/Rendering) | 绘制、玻璃材质、图标、按钮矩形和键盘焦点 | 以位图为输入，消费当前状态。面板的按钮由绘制布局生成 |
| [Diagnostics](../src/Diagnostics) | 临时图片、命中检查、渲染样张与性能探针 | 随预览程序发布。常规启动不运行基准测试、不生成报告 |

Windows Forms 提供窗口和消息泵，WPF 的图像接口负责调用 WIC，绘制走 GDI+。UI 线程持有场景和计时器。后台线程提取新图标后交给 UI 线程，双方不同时操作同一位图。

## 桌面会话与恢复

[DesktopSession](../src/Host/DesktopSession.cs) 在当前 Windows 会话内用命名互斥量限制实例数，维护一个托盘入口和一套桌面选项。再次普通启动会通知已有实例打开设置。`--controls` 请求快捷设置，重复的登录启动请求直接返回。显示设置变化和睡眠恢复通知经 340 ms 合并后复核布局，仅在屏幕、可绘制范围或 DPI 变化时重建。

[LoginStartup](../src/Platform/LoginStartup.cs) 将 `Cove.exe --startup` 注册为当前用户启动文件夹中的 `Cove.lnk`。升级时检查路径、参数、已有偏好和 Windows 禁用记录，确认快捷方式可读后才移除对应的旧 Run 项。用户从外部删除了启动项时，仅凭 JSON 不会重建。卸载时校验目标路径和参数，保留其他副本的快捷方式。登录启动时 [LoginReadiness](../src/Host/LoginReadiness.cs) 最多等待 Explorer 15 秒。超时仍尝试显示界面。`startup.log` 仅记录时间、启动阶段及异常类型和错误码，超过 16 KiB 后重新写入。

[PowerMenu](../src/Host/PowerMenu.cs) 在顶栏、Dock 和托盘菜单共享操作。Dock 最左侧 Windows 图标直接显示六项电源与会话命令，菜单锚定在图标上方。打开菜单和执行请求时均查询电源能力。现代待机可提供睡眠，休眠需要 S4 和完整休眠文件。[SessionPower](../src/Host/SessionPower.cs) 合并并发请求，注销、重启和关机默认取消，确认后由 [PowerActions](../src/Platform/PowerActions.cs) 在后台向 Windows 提交请求。按需临时启用已有的关机权限，不强制关闭应用。休眠和睡眠调用可能在唤醒时返回。

[DesktopLayout](../src/Host/DesktopLayout.cs) 按显示器句柄和物理屏幕坐标持有 [EdgeReservations](../src/Platform/EdgeReservations.cs)。启用的顶栏与常显 Dock 各用一个不显示、不激活的 AppBar 窗口，分别注册、查询、按目标厚度预留，收到位置变化通知后合并处理。顶栏为 35 DIP。底部为 76 DIP × 密度上限，加上方 4 DIP 和下方 6 DIP。动态图标数量、放大及弹窗不改变工作区。Explorer 重启后重新注册，取消常显、切换预览或退出时释放相应占位。绘制范围按系统工作区加回 Cove 预留条带计算。接管前测量当前屏幕的原生任务栏，仅在它与系统扣除的底边一致时复用对应高度。隐藏成功后才向屏幕底边扩展画布，其他工具栏的空间仍保留。

换主屏、切换分辨率和恢复睡眠时，暂停旧布局的 AppBar 定时器。会话合并显示变化后释放已消失、已移动或被替换的屏幕占位，仍在原位的屏幕也重新协商一次。这样可以避免 120 ms 的位置回调抢在 340 ms 的换屏处理之前提交旧坐标。

[TrayBridge](../src/Platform/TrayBridge.cs) 的隐藏窗口和资源管理器同名，都是 `Shell_TrayWnd`。同进程代理转发 `ABM_QUERYPOS` 时，调用可能返回成功，矩形却保留原始输入。Cove 协商工作区时临时降低自己的代理窗口顺序，完成后立即恢复。不会调整资源管理器窗口的层级、强写系统工作区或重启资源管理器。

换屏回归时保持托盘接管，连接虚拟屏并设为主屏，检查每块屏的 `rcWork.Top` 与顶栏下边缘。断开后再检查实体屏，并验证托盘仍可接收新图标。以 125% 缩放、顶栏高 35 DIP 为例，屏幕顶部为 0 和 12 时，工作区顶部应分别为 44 和 56。若退出 Cove 后独立 AppBar 仍无法改变工作区，需单独排查当前 Explorer 会话。

独立模式使用 PerMonitorV2，每个目标屏幕有自己的 `WS_EX_LAYERED` 窗口、布局和材质缓存。窗口跟随屏幕工作区。关闭「在所有显示器上显示」后只保留主屏。[DesktopVisibility](../src/Platform/DesktopVisibility.cs) 优先读取前台窗口的 DWM 边框范围，失败时用窗口矩形。程序坞与顶栏分别判断相交。普通应用仅当外框和客户区都覆盖整屏（容许边缘 2 像素误差）时抑制边缘唤出。带标题栏或可缩放边框的最大化窗口仍可唤出。客户区无法读取时按边框样式回退，完全模拟无框游戏的自定义窗口仍可能误判。

[DesktopWindow](../src/Host/DesktopWindow.cs) 每屏定时检查前台窗口，常态间隔 550 ms，全屏或游戏时为 900 ms。开启自动隐藏后每 65 ms 检查指针，前台几何单独限频。指针在工作区下沿停留至少 90 ms 后唤出 Dock，离开后留出 390 ms。操作面板、预览卡片或拖动时保持展开。普通应用全屏仅收起所在屏的 Dock，顶栏由「显示顶部状态栏」控制。切换全屏时只尝试一次不抢焦点的置顶，不持续争抢层级。

[GameDetector](../src/Platform/GameDetector.cs) 只检查每个屏幕当前可见的应用。在后台只读查询当前用户的 `GameConfigStore`，按完整可执行文件路径匹配，按需刷新，至少间隔 30 秒。英雄联盟客户端窗口类（RCLIENT）以及已知的大厅、登录器进程优先排除，实际对局窗口类（RiotWindowClass）可在无法读取进程路径时独立识别。窗口化游戏只影响前台窗口主要所在的屏幕。全屏时额外检查 Unity、Unreal、SDL 窗口类、常见模拟器的可执行文件名和游戏安装路径。SDL 游戏的客户区和外框都需覆盖屏幕，按窗口类匹配时排除 ffplay 和 scrcpy。只有前台应用覆盖整屏时才使用 Windows 的独占 Direct3D 信号。此识别依赖系统记录及经验规则，可能误判或遗漏。

AppBar 收到全局 `ABN_FULLSCREENAPP` 事件时，复用 100 ms 的窗口变更合并逻辑，逐屏检查可见应用。鼠标在顶栏区域请求激活前也会复核，防止全屏切换时残留的按钮抢走第一次点击。游戏仍在同一屏幕全屏显示，且窗口句柄和进程 ID 均未变化时，短暂失去独占信号仍保持游戏状态。窗口化、最小化或被其他普通应用覆盖后重新判断。

桌面窗口创建时带有 `WS_EX_TRANSPARENT`，首帧提交前允许鼠标直接穿透。进入游戏时让整块交互层恢复穿透，收起面板和预览，隐藏背景，释放顶栏窗口，提交一帧全透明图像并取消置顶。游戏期间跳过后续图像提交，不修改用户的显示偏好和 AppBar 占位。首次显示桌面或退出游戏时，先在保持鼠标穿透的情况下置顶主窗口，再定位玻璃背景、创建顶栏并重绘整屏，最后恢复按钮命中。这样即使 Explorer 在显示桌面时将桌面移到普通窗口前方，顶栏画面和按钮也会一起留在上层。

顶栏图像和鼠标命中分开提交。全宽顶栏从同一张画布提交到不接收输入的薄分层窗口，主窗口只在左侧入口、媒体、托盘和状态区域保留命中像素。指针位于顶栏时每 70 ms 检查 Shift，按住时整条顶栏允许鼠标穿透。标题变化时重绘顶栏，Dock 动画不更新这个窗口。系统托盘请求应用重新登记图标也会发出 `TaskbarCreated`，处理时核对 Explorer 的任务栏句柄，避免把图标刷新误当作 Explorer 重启。

[DesktopSurface](../src/Platform/DesktopSurface.cs) 让 GDI+ 和内存设备上下文共用一张自顶向下的预乘 Alpha 位图。首次提交整面，后续将重绘区域裁到画布内，先清为透明，再绘制相交图层，最后通过 `UpdateLayeredWindowIndirect` 提交脏矩形。全透明像素允许点击穿透。每屏仍需常驻完整画布，关闭时释放位图、绘图对象与原生句柄。分层窗口提交遇到 Win32 错误时尝试切回窗口预览。

隐藏系统任务栏默认关闭。所有目标屏的分层窗口成功提交首帧后才启动 [TaskbarLease](../src/Platform/TaskbarLease.cs) 的 `--taskbar-guard` 守护进程。它在改动前将本会话的可见任务栏标识写入 `%LOCALAPPDATA%\Cove\taskbar-<会话号>.json`，仅对匹配的 Explorer 窗口调用 `ShowWindowAsync`。新版恢复记录带 `VisibilityOnly` 标记，不修改 Windows 自动隐藏设置。仅在恢复旧版记录时按原值还原系统设置。关闭多屏时只隐藏主屏任务栏。每 1.8 秒复核一次，显示器插拔后重新记录句柄。无法保存恢复信息或确认隐藏时放弃接管。

关闭选项、切回预览、主进程退出时，守护进程还原原先可见的任务栏。同一会话用互斥锁保护守护交接，恢复记录带有所有者标识。旧守护未退出前不接管，记录损坏时保留原文件。主进程收到守护进程的退出通知时，会确认退出的是当前守护进程并排除主动停止。若守护进程意外退出，主进程释放托盘桥、尝试恢复任务栏并提示用户。两个进程同时停止时无法立即恢复。重新启动可用记录恢复后再应用配置，`--restore-taskbar` 会同时关闭隐藏偏好，并保留其他版本写入的未知配置项。窗口操作仅匹配重新枚举的任务栏句柄和 Explorer 进程号。

### 托盘与后台应用

独立桌面成功隐藏 Windows 任务栏后，所有屏幕共用一份 [SystemTray](../src/Platform/SystemTray.cs)。[TrayBridge](../src/Platform/TrayBridge.cs) 用独立 STA 的隐藏窗口接收系统托盘消息，在启动过渡结束后发出一次 `TaskbarCreated`，让运行中的应用重新登记图标。它把通知区域、图标位置查询和 AppBar 数据转给 Explorer，不注入 Explorer。恢复任务栏或切换到预览时先停止接收，再交还任务栏。接收窗口初始化失败时会在本次会话里恢复原生任务栏。

消息使用 Windows 非公开的托盘传输布局。应用可能忽略重新登记，版本升级也可能改变兼容性。右键顶栏箭头可请求刷新。正常运行以事件为主，批量合并短时间内的图标变更，打开面板时顺带清理已退出的窗口。托盘面板的标题和提示取自应用与实时登记数据，图像不会写入配置。对固定图标的更新会重绘顶栏，其他状态仅在面板展开时绘制。

[TrayLayout](../src/Core/TrayLayout.cs) 保存最多 3 个固定项及拖动后的顺序。持久标识优先使用登记 GUID 的摘要，其余取应用标识或路径与图标编号的组合摘要。同一应用多实例会分开显示，但缺少稳定 GUID 时重新启动后的实例顺序可能改变。实际点击按当次登记标识校验，防止已退出的图标把点击转给相邻应用。[TrayActions](../src/Host/TrayActions.cs) 单独处理图钉和拖放，[TrayPanel](../src/Rendering/TrayPanel.cs) 沿用现有玻璃面板和命中机制，每页 16 项，最多展示 200 项。

右键图标时，宿主等待鼠标捕获释放后按登记版本发送应用回调。若约 650 ms 后宿主仍在前台，目标未改变，且 [TrayPopup](../src/Platform/TrayPopup.cs) 未检测到目标线程正在跟踪菜单或附近的可见弹窗，则显示本地菜单。失焦、后续点击和按键会使待处理的回退请求失效。应用菜单接管焦点时，Cove 保留「后台应用」面板和当前页。焦点尚未返回时，复用桌面计时器识别面板外的新点击。菜单中保留独立图标副本。自绘菜单和较慢的应用可能无法准确判断，可用 Ctrl + 右键直接进入本地菜单。

## 版本检查

[UpdateMonitor](../src/Host/UpdateMonitor.cs) 由桌面会话管理。手动和自动请求共用一次网络查询，结果同步到各屏。自动检查默认关闭，主动开启时立即检查，后续启动延迟 30 秒检查，完成后每 24 小时再查。关闭自动检查时取消纯后台请求。只持久化开关，重启后不保留上次结果。

[ReleaseFeed](../src/Platform/ReleaseFeed.cs) 在后台读取仓库的公开 Atom 发布列表。响应限 512 KiB，超时 12 秒。禁用自动跳转、Cookie 和 XML 外部实体，只解析本仓库合法的版本标签，按语义化版本排序并忽略构建元数据。无有效条目或网络错误时提示重试。用户点击「查看新版」才打开固定仓库的对应发布页。

## 配置位置

配置位于当前用户的 `%LOCALAPPDATA%\Cove`。保存时先写临时文件再替换，未找到或无法解析时回退到默认值。

| 文件 | 内容 |
| --- | --- |
| [desktop.json](../src/Core/DesktopOptions.cs) | 桌面模式、Dock 自动隐藏、多屏、外观、壁纸文件路径等。旧版 SmartHide 不映射到 DockAutoHide，升级默认常显。登录启动由用户手动开启，实际状态由启动文件夹、兼容的旧启动项和系统禁用记录共同决定 |
| [dock.json](../src/Core/DockArrangement.cs) | 自定义顺序与应用组。只保存稳定标识的 SHA-256 摘要，不保存临时窗口句柄。启动目标仍由当前可用应用提供 |
| [quick.json](../src/Platform/QuickSettings.cs) | 四个不重复的快捷入口标识及顺序 |

## 应用列表与事件

1. [TaskbarPins](../src/Platform/TaskbarPins.cs) 枚举当前用户 TaskBar 目录的快捷方式，并只读解析 HKCU 下 Explorer 的 `Taskband\Favorites`。该私有格式只提供候选和顺序。逐段检查长度、根目录标识与扩展结构，文件名必须匹配实际枚举到的快捷方式，AppsFolder 标识必须通过 Shell 属性核验。无法识别或无权读取时回退到可验证的快捷方式，可能遗漏打包应用或丢失原顺序。
2. [RunningApps](../src/Platform/RunningApps.cs) 枚举可切换的顶层窗口，过滤自身、工具窗、系统外壳和 DWM 隐藏窗口，按进程查询可执行文件路径及应用标识。对于部分旧式打包应用，尝试从宿主的子窗口定位进程。进程受限、窗口宿主特殊时，可能无法获得准确身份。
3. [DockModel](../src/Core/DockModel.cs) 按启动入口去重固定项，保留同一标识下的不同快捷方式。每个窗口仅归入一组，优先匹配应用标识，再参考路径、资源管理器特例和是否带参数。身份相同的多个配置未必能准确区分。其余窗口依次用应用标识、路径、窗口句柄分组，沿用已有组的相对顺序，焦点切换不会主动重排。
4. [DesktopActions](../src/Host/DesktopActions.cs) 将前台变化、最小化、创建、销毁和显隐等 WinEvent 合并到 100 ms 的一次性定时器，再请求后台重新枚举窗口。纯焦点变化也走这条路径。[PinEvents](../src/Platform/PinEvents.cs) 用注册表异步通知跟踪值变化，每次通知后重新注册。[DesktopFeed](../src/Platform/DesktopFeed.cs) 同时监听快捷方式目录。两类固定项通知均会请求重读固定项和窗口，通知不可用时可按 F5 手动刷新。
5. 后台 STA 线程等待事件，合并积压请求，普通窗口刷新复用固定项。新出现的分组或固定项数据发生变化时才提取图标，经 `BeginInvoke` 交给场景。退出时先停止接收回调、注销窗口与固定项订阅，再唤醒后台线程退出。
6. [DockArrangement](../src/Core/DockArrangement.cs) 将原始应用列表映射为可排序与合并的程序坞槽位。当前不可用的成员不占位，组内只剩一个成员时直接显示它。多屏共享排列，在同一 UI 线程刷新。「更多应用」按同一顺序从首个未显示的槽位开始分页，保留应用组。

### 程序坞操作

- [DockMenus](../src/Host/DockMenus.cs) 按窗口数和固定状态生成可用操作。[DockContextMenu](../src/Host/DockContextMenu.cs) 以放大后的图标顶边为锚点，在当前屏幕工作区内定位。窗口切换和关闭都复核进程与句柄，关闭只发送 `WM_CLOSE`，应用自行处理保存提示。
- [DockPins](../src/Platform/DockPins.cs) 在读取系统记录后合并本机设置。取消系统固定项只将标识摘要记入 `DockPins/hidden.json`，仍允许匹配已打开的窗口。用户新增的固定项保存为同目录下以排序标识命名的快捷方式，打包应用额外写入 AppUserModelID。更改后所有显示器重读固定项。
- [DockRecent](../src/Platform/DockRecent.cs) 仅在打开有明确应用标识的菜单时，由现有 STA 工作线程查询 Shell 自动生成的最近与常用记录。过滤远程路径、重解析点、快捷方式和可执行文件，最多保留四项。结果到达时若菜单已关闭或鼠标正在选择，则放弃更新。打开文档复用文件拖放入口，路径不写入配置。
- [DockShellMenu](../src/Platform/DockShellMenu.cs) 通过 `IContextMenu` 请求对应对象的系统菜单，转发子菜单和自绘消息。只有用户选择命令后才调用 Shell。此入口与应用的任务栏跳转列表相互独立。

- [DockActions](../src/Host/DockActions.cs) 按应用键核对按下与释放目标。启动固定项使用原快捷方式或 `shell:AppsFolder` 入口，切换或最小化前核对窗口和进程。注册 Shell 通知成功后，`HSHELL_FLASH` 为非前台窗口添加提醒标记，激活或销毁时清除。
- [DockPreview](../src/Host/DockPreview.cs) 使用不激活的独立窗口。只为当前页注册 DWM 缩略图，翻页、更新或销毁时注销。标题和关闭按钮位于缩略图上方，避免被 DWM 覆盖。按下和松开必须在同一目标，翻页或刷新会取消尚未完成的点击。关闭后以系统窗口列表为准，保留其余窗口的相对顺序。应用组先列成员，关闭按钮只出现在具体窗口上。
- [DockFiles](../src/Host/DockFiles.cs) 只接收有完整路径且存在的文件。桌面程序通过独立参数接收路径，打包应用使用 `ActivateForFile`，资源管理器只定位第一个文件。常见命令行宿主和脚本宿主禁用文件投递与最近文档，普通启动保持可用。相同程序的不同 AppID 分开处理，归属不明时限制批量关闭。文件投递只保留可验证的配置选择参数，路径型配置参数要求绝对路径。多配置窗口缺少可靠启动参数时，禁止重建启动命令。

## 系统状态与隐私

[SystemStatus](../src/Platform/SystemStatus.cs) 读取前台线程键盘语言、电源状态、网络接口及默认播放设备。网络只查询本机路由、网关和接口状态，未主动探测互联网。常规读取复用最多约 15 秒的网络结果，网络地址或电源模式变化会要求重查。音量、默认设备等通知合并后转交 UI 线程，切换默认输出时重新绑定 Core Audio。没有可用输出时保留系统声音设置入口。

只要启用了顶栏或打开了「快捷设置」，每 5 秒补查基础状态。自动避让不关闭此项检查。快照未变就不重绘。最小化或调整窗口大小时暂停这一定时器，固定项订阅仍在。

[QuickControls](../src/Host/QuickControls.cs) 在打开面板时读取设备状态。面板打开期间每 10 秒刷新布局、输出设备和按需查询的蓝牙状态。亮度在展开或换屏时重新读取，不定时查询外屏亮度。面板关闭后停止这组定时刷新，过期的异步结果不会更新下一次打开的面板。[QuickMenus](../src/Host/QuickMenus.cs) 处理入口编辑、设备选择和系统设置跳转。

[BrightnessWrites](../src/Platform/BrightnessWrites.cs) 按物理设备标识串行提交亮度，面板收起后保留最后一次调整。重新打开时等提交完成再读取。播放设备变化会立即请求面板刷新，若已有读取在途，再补读一次。

[MediaControls](../src/Host/MediaControls.cs) 在各屏顶栏和快捷设置间共享一个 [LocalMedia](../src/Platform/LocalMedia.cs) 实例。它订阅 Windows 当前会话、会话列表、曲目信息和播放状态变化，将连续通知合并到 UI 线程。正常由事件触发更新，缺失通知时有会话每 12 秒、无会话每 30 秒复核一次。界面内容变化时才刷新媒体区域。关闭顶栏并收起所有快捷设置后解除订阅。曲名和艺人信息只在内存中使用。

读取和发送命令串行执行。鼠标按下时记录曲目快照和命令，松开时校验两者。发送前再次校验系统会话、可用操作和播放状态，优先使用明确的播放或暂停指令。若目标已经改变则放弃本次操作。不会发送影响其他播放器的全局模拟按键。

| 快捷设置 | 实现与限制 |
| --- | --- |
| 输出设备 | [QuickDevices](../src/Platform/QuickDevices.cs) 通过 WinRT 枚举可用播放设备。分别读取系统和媒体输出，使用非公开的 `IPolicyConfig` 只切换尚未匹配的角色，再次读取结果以识别部分失败。保留通信角色。系统版本或策略可能限制切换 |
| 应用混音 | [AudioMixer](../src/Platform/AudioMixer.cs) 枚举默认设备上的非过期 Core Audio 会话，按进程名合并。同名会话显示最高音量，调节时写入组内所有会话 |
| 蓝牙 | 配置蓝牙磁贴后读取无线电状态，开启时尝试枚举已连接的经典蓝牙和低功耗蓝牙设备，并按设备容器匹配驱动缓存的可选电量值。配对交给系统向导 |
| 亮度 | [MonitorLight](../src/Platform/MonitorLight.cs) 根据当前窗口所在显示器解析活动显示路径。唯一内置屏走 WMI，单一物理外接屏尝试 DDC/CI。后台串行写入，拖动期间只保留最新待写值。无法唯一定位或设备不支持时保留显示设置入口 |
| 媒体 | 从 Windows 当前媒体会话读取标题、艺人及可用命令。播放控制发给面板已读取的会话，能力由播放器提供 |

常规枚举只检查标题长度，窗口菜单和缩略图按需读取标题。窗口缩略图不保存为图片。应用路径和启动参数不写入性能报告。桌面配置可包含自选壁纸的完整路径。显式执行 `--render` 会保存包含当前壁纸、应用图标、名称及状态的图片，分享前应检查内容。用户主动调整的音量、静音、默认输出和亮度在退出时不会回滚。

## 帧调度

1. Dock 图标按固定逻辑格命中。放大强度和焦点由两个临界阻尼弹簧推进。程序坞与顶栏分别跟踪显隐进度。面板使用 `PanelMotion` 控制开合，时间和中途反向的规则见[视觉与交互设计](design.md#悬停与面板)。
2. 同一 UI 线程的窗口共用 [FrameDriver](../src/Platform/FrameDriver.cs) 的帧时钟。Dock 指针输入可直接启动绘制，其他动画由 WinForms 的 Idle 回调启动。每轮按同一单调时钟推进所有活动窗口，首步取 1/120 秒，暂停后的单步上限 100 ms。
3. [窗口每帧](../src/Host/PreviewWindow.cs)在推进状态前选取重绘区域。普通悬停使用 `DockDirty`，面板动画使用 `PanelDirty`，覆盖完整位移、阴影和取整余量。图标同时运动或面板刚关闭时取两者外接矩形，清除残影并更新选中点。更改外观时还覆盖新旧布局，顶栏显隐单独刷新顶部区域。[场景](../src/Rendering/Scene.cs)按裁剪区绘制相交的图层。
4. 窗口预览调用 `Update()` 处理失效区域。独立模式直接提交动画帧，其他失效区域仍在 `OnInvalidated` 中按顶部、底部和其余区域分别合并。提交后由工作线程调用 `DwmFlush` 等待合成，失败则短暂等待。等待期间 UI 线程只更新悬停目标和反光位置，下一轮合并绘制。任一时刻最多有一个合成等待任务，显示器实际呈现仍取决于系统。
5. 动画收敛后停止连续绘制，申请 UI 线程 EcoQoS，交回 Windows 消息泵。申请失败时仍可等待消息。启用顶栏时按下一个整分钟唤醒时钟，关闭此选项后只预约日期变更。应用及状态更新、遮挡恢复、输入和壁纸变化可独立触发重绘。
6. 窗口预览在最小化时暂停动画与时钟。尺寸连续变化时复用上一套布局临时缩放，稳定 160 ms 后再解码。

这套循环借鉴 [Muelle 主循环研究](muelle.md)。评估空闲开销时，还需计入每屏的前台检测、状态补查、事件订阅和后台读取。

## 图形与资源所有权

- [WallpaperSession](../src/Platform/WallpaperSession.cs) 管理每个窗口当前选图，桌面会话负责保存选择。系统模式依次尝试系统 API、当前用户桌面设置和 Windows 缓存。手动选图失败保留原图，启动时无法加载已保存图片则尝试系统背景，仍不可用时使用中性底。系统壁纸通知经 160 ms 合并，未监控目录。
- [Wallpaper](../src/Platform/Wallpaper.cs) 按内容识别 JPEG、PNG、BMP，处理 EXIF 方向及透明像素，解码后释放源文件流。预览按窗口比例居中填充，独立模式先按显示器全屏尺寸填充，再裁出工作区。各屏使用同一张静态图。解码后的工作区尺寸和所有像素均一致时，窗口共享只读壁纸位图，最后一个窗口释放时才销毁。透明合成表面和材质缓存仍按屏独立。独立多屏背景、动态壁纸、系统拼贴和跨屏拉伸暂未复刻。
- [Scene](../src/Rendering/Scene.cs) 接管背景位图并释放旧图。内置图标使用 160 像素方图，日期变化时更新日历图标并丢弃日历面板缓存。首次绘制 Dock 时生成底板和阴影，随后在缓存上叠加指针高光，再绘制图标和运行标记。
- [AppArtwork](../src/Platform/AppArtwork.cs) 优先从 AppsFolder、可执行文件和快捷方式提取图标，保留透明通道，按需裁掉过大的透明边界。失败时尝试窗口图标，仍不可用则显示名称首字符。[AppDock](../src/Rendering/AppDock.cs) 按分组键缓存 96 像素方图，替换或移除时释放旧图。

## 玻璃渲染路径

独立桌面的液态和磨砂材质使用 [DesktopBackdrop](../src/Platform/DesktopBackdrop.cs) 与 `Glass.Coating`。同一 STA 共享 Compositor。每屏一个不激活、鼠标穿透的背景窗口，位于前景分层窗口紧下方。两个圆角视觉对象使用 `CreateHostBackdropBrush`，同步程序坞与面板的显示位置与透明度。DWM 处理下层画面，Cove 不读取或留存这些像素。前景只缓存预乘 Alpha 色调、阴影与边缘高光。高对比度、远程会话、合成不可用或关闭系统透明效果时，回退到更浓的半透明底，系统透明效果切换后重新判断。

窗口预览使用 [Glass.Bake](../src/Rendering/Glass.cs)，将目标矩形向外扩约 26 DIP，裁到当前壁纸范围内。磨砂与纯色共用两级缩放模糊路径，纯色在合成时采用固定底色。临时采样缓冲在生成材质后释放。

「液态」对应 `Finish.Clear`。[LiquidGlass](../src/Rendering/LiquidGlass.cs) 在预览中将原图与一张柔化后的局部图混合。直边用实际距离，圆角由归一化坐标上的曲线 F(u) + F(v) = 1 描述，其中 F(t) = t⁴(2 − t)²。梯度给出圆角法线和近似距离。边缘沿法线对原图做双线性采样，红蓝通道轻微错位，再叠加定向明暗和高光。面板内部根据局部亮度调整浅色覆盖。

[指针反射](../src/Rendering/Reflections.cs)由鼠标移动和离开事件驱动。启用液态材质与过渡动画时，`MoveLight` 将指针前后位置各向四周扩约 110 DIP，分别与 Dock 和完全展开的面板相交，返回覆盖这些区域的外接矩形。位置不变时不请求额外重绘。高光单独绘制，不重算折射，也不新增轮询。

## 可选桌面手势

[DesktopGestures](../src/Host/DesktopGestures.cs) 统一管理会话中的鼠标监听和触发角计时。两个选项独立存储在 `desktop.json`，旧配置缺省为关闭。切换为窗口预览或退出时注销监听并停止计时。显示器变化时清空停留状态，使用新的物理屏幕边界和 DPI。

- [DesktopClick](../src/Platform/DesktopClick.cs) 在消息窗口注册 Raw Input，不拦截原始点击。先验证 Explorer 桌面层级，排除拖动、组合键、双击中的第二次点击与面板消失期间的点击。后台用 MSAA 检查图标和文字，最多一个待处理查询。遇到新输入、焦点切换或查询超过 750 毫秒时丢弃结果。桌面图标整体隐藏时要求命中 Explorer 的桌面容器且图标列表确实不可见。
- [HotCorner](../src/Core/HotCorner.cs) 使用每个目标显示器右上角 8 × 8 DIP 的区域。开启时所有显示器共享一个 70 毫秒计时器，连续停留至少 300 毫秒后检查目标屏幕的全屏窗口。移出周围约 16 DIP 后才能再次触发。启动、解锁或拖动时进入角落不会在原地触发。「手势」页允许直接试用，其他面板仍会阻止手势。
- [ShellGestures](../src/Platform/ShellGestures.cs) 通过 `SendInput` 成批发送 Win + D 或 Win + Tab，跳过用户正在按住修饰键或目标键的情况。若系统仅接收部分输入，只补发必要的抬键事件。实测接管托盘时，`Shell.Application` 的 `ToggleDesktop` 和 `WindowSwitcher` 可能正常返回却没有实际效果。避免混用两条路径，防止重复触发。

手势回归验收时，保留隐藏 Windows 任务栏和显示原任务栏两种配置，分别检查单击空白处后窗口确实收起、再次单击恢复。退出全屏游戏后再切换一次，确认各屏顶栏始终可见、按钮能响应。逐屏检查指针停留后是否显示系统窗口预览并可按 Esc 退出。离线自检用屏幕外的独立窗口验证游戏前后顶栏和主窗口的置顶状态，不发送 Win+D 或操作用户的窗口。

## 设置与面板缓存

[Panels](../src/Rendering/Panels.cs) 将「设置」图标、F2 和右键「桌面设置」统一映射到 `Command.Settings`。每个场景记录上次选择的标签，初始为「外观」。五个标签使用相同的锚点和尺寸。切换标签只换内容，已展开的面板保持原位。

| 缓存 | 生成与复用 | 失效条件 |
| --- | --- | --- |
| `plate` | Dock 玻璃与阴影 | 材质、密度、图标槽位数或背景位图变化，包括窗口尺寸稳定后重新解码 |
| `settingsGlass` | 五个设置标签共享的空白玻璃和阴影，绘制控件前复制 | 同底板。切换标签复用这层 |
| `controlsGlass` | 快捷设置的玻璃、阴影及液态模式下七块控件的二次折射。状态变化时复制底图重画内容 | 同底板。面板高固定为 444 DIP，设备可用性变化无需重新折射 |
| `panel` | 只保留最近一张带内容和阴影的面板 | 面板类型或关联图标改变、内容或相关日期更新、「更多应用」翻页与应用列表更新，或材质缓存失效 |

生成液态快捷设置底图时，`RefractInset` 从同一份未改动的面板副本采样。二次折射和指针高光共用 [ControlRows](../src/Rendering/ControlCenter.cs) 给出的四块磁贴及声音、亮度、媒体卡片边界。设置背景时已有面板就准备当前页，否则预先生成设置页。

开合时复用原分辨率的面板和阴影。液态面板在最终采样位置淡入淡出，反向时纹理也保持原位。磨砂与纯色保留平移，绘制与命中共用取整后的物理像素偏移。完全展开后再叠加指针高光和键盘焦点框。场景销毁时释放背景、图标和各层缓存。

## 测量边界

[Probe](../src/Diagnostics/Probe.cs) 复用窗口消息泵，绘制到内存画布。`idle`、`sweep` 和 `popup` 使用固定样例，分别测静置、扫过图标和反复开合设置面板。`sweep` 同时移动图标焦点与反射高光。`live` 额外接入真实应用与状态订阅，报告包含固定项、窗口、分组、已取得图标及列表更新次数等统计。这些离屏测量均不包含分层窗口提交、多屏避让检测或任务栏守护，不能代表整个桌面会话的开销。详见[性能记录](performance.md)。

`popup` 每 430 ms 切换一次设置面板。打开耗时从触发命令计到首个动画帧绘制完成，已排除启动时的预生成工作。帧间隔只统计同一次开合中的相邻帧。单帧耗时覆盖状态推进和离屏绘制，计时在等待桌面合成前结束。

## 回归检查

运行 `pwsh -NoProfile -File .\build.ps1 -Test`。以下检查使用构造数据、临时文件与离屏绘制。

- [桌面](../src/Diagnostics/DesktopChecks.cs)和[程序坞](../src/Diagnostics/DockChecks.cs)覆盖多屏坐标、遮挡判定、隐藏后透明度、配置读写、分组合并与拆分、文件参数传递。
- [快捷设置](../src/Diagnostics/QuickChecks.cs)与[交互](../src/Diagnostics/PreviewChecks.cs)覆盖磁贴布局、滑块映射、设备缺失、命中、分页、设置标签、焦点和动画收敛。
- [壁纸](../src/Diagnostics/WallpaperChecks.cs)和[玻璃](../src/Diagnostics/GlassChecks.cs)覆盖解码、文件释放、圆角透明边界、二次折射、指针高光移除、不同缩放下开合反向时的纹理位置。

实机仍需验证混合 DPI、显示器拔插、休眠恢复、全屏让位、窗口预览与切换、设备控制和可访问性。任务栏需分别核对已启用自动隐藏、守护进程启动失败、主进程异常退出和 Explorer 重启。离屏检查无法验证这些系统行为。
