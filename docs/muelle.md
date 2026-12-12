# Muelle v0.1.36 的 Dock 运行机制

Muelle 的主循环只在动画期间持续刷帧，但静止时仍有后台唤醒。要做低占用 Dock，应分别追踪下一帧由谁触发，以及哪些线程仍在检查系统状态。以下核对了 [v0.1.36][release] 的[源码提交][commit]，未运行程序或测量本机性能。

## 动画什么时候停

[主循环][loop]在没有动画时启用 EcoQoS，用 `GetMessageW` 阻塞等待。放大、滑动、重排、弹跳、最小化或副屏动画[仍在进行][active]时，先用 `PeekMessageW` 处理积压消息，再推进一帧，用 `DwmFlush` 等待合成节奏。高刷屏可能增加每秒计算次数。

[主绘图设备][gfx]显式选用 [WARP 软件光栅化][warp]，把 Direct2D 绘制的表面交给 Windows Composition。屏幕、缩放、外观和项目等[场景参数][stage]相同就复用主屏布局。图标放大时直接调整已有[视觉对象的位置和尺寸][scene]。因此评估成本要同时看 CPU 绘制和桌面合成。

## 哪些变化由系统通知

[Shell Hook 与进程外 WinEvent][hook]分别捕获窗口创建、销毁、激活，以及最小化、还原、位置变化和虚拟桌面切换造成的窗口隐藏与重现。已跟踪窗口的标题变化[跳过列表重扫][shell]。窗口成批变化时[重置计时器][move]，等待 [40 ms][delays] 后[合并同步][enforce]，减少打开一组应用时的重复工作。

[主顶栏][primary]集中订阅[网络变化][network]、[音量变化][audio]和托盘注册表变化。托盘还监听 [UI Automation 结构事件][uia]。后台线程合并连续刷新请求，正常连接时阻塞等待。有托盘记录却无法连接时，[重试间隔][tray]从 1 秒开始逐次加倍，最长 30 秒。

## 静止时仍有哪些唤醒

| 条件 | 实际行为 |
| --- | --- |
| [启用边缘唤出][hide] | [独立线程][edge]通常每 80 ms 查询指针，离目标边缘不足 [96 px][near] 时改为每 16 ms。指针停在边缘仍有成本。 |
| [全屏应用遮住主 Dock][full] | 每 [3 秒][interval]复核前台状态，补偿漏发的退出事件。若仅副屏全屏，末尾的取消条件没有检查副屏标记，需单独验证。 |
| 顶栏显示动态信息 | [时钟][clock]对齐整分钟。显示输入法模式时每 500 ms 检查一次，开启且显示系统监视器时由主栏每 2 秒采样，隐藏即停。[计时参数][meter]和[启停条件][tick]可对照查看。 |
| [应用角标监听已启动][badge] | [每秒检查通知数据库版本][check]，变化才重读角标。数据库格式变化可能使该功能失效。 |

## 多屏、设置与任务栏恢复

各屏共享窗口列表。按屏筛选时，程序把待更新的窗口句柄[放入集合去重][display]。副屏按各自缩放建立[独立视图][mirror]，该版本的副屏配置关闭自动隐藏、智能隐藏和小组件。通常收到 [DPI 变化][dpi]立即重建，显示器插拔等连续通知再延迟 120 ms 复核。

[独立的 Tauri 设置程序][settings]先[写入配置][write]，再用[注册窗口消息][link]通知 Dock 重读。设置程序也承担后台更新，关闭设置窗口后仍可能短暂启动。

[接管线程][take]先等守护进程就绪，再[保存原自动隐藏状态][backup]并隐藏系统任务栏。备份失败就放弃接管。正常退出时[恢复并验证][restore]。若用户启用了开机自启，注销或关机时会保留自动隐藏状态。Explorer 重启或睡眠唤醒后[延迟 600 ms 再接管][resume]。

守护进程同时等待主进程退出与恢复请求。若 [5 秒][limits]内两者都没发生，就[检查界面响应][probe]。连续 4 次未响应先还原任务栏，连续 12 次确认窗口卡死才[考虑替换进程][health]。

## 如何判断占用

[官网数据][stats]写 Dock 空闲 3.1 MB，[项目说明][private]另称私有内存约 17 MB，未说明两者是否来自同一版本和测试条件。动画结束后约 3 秒，若[既无悬停也无动画][trim]，程序会[收缩工作集][empty]。这些数值不能代替常驻进程合计。[测量脚本][measure]默认预热 20 秒、静置 10 秒，逐进程列出私有提交量、私有工作集、工作集和 CPU 时间。它只区分守护进程与其余同名进程，可能把[搜索进程][search]也标成 Dock，未测 GPU 或动画帧耗时。

## 给本项目的建议

1. 首版让图标和玻璃底板分别复用，记录每次请求下一帧的原因。静置时检查帧提交数和线程唤醒次数，分别测试指针停在屏幕中央与边缘。
2. 跨屏只共享应用状态，各屏独立判断全屏和缩放。加入副屏游戏退出、不同 DPI 热插拔、睡眠唤醒、Explorer 重启和主进程异常退出测试，逐项核对原任务栏状态。
3. 测量时按进程角色汇总私有提交量、私有工作集与 CPU 时间，另看 GPU、桌面窗口管理器负载和滑过图标时的第 95 百分位帧间隔。首版先省去通知数据库轮询。

[release]: https://github.com/crafter-station/Muelle/releases/tag/v0.1.36
[commit]: https://github.com/crafter-station/Muelle/commit/a7d8a99a2c4dad33764e89f19758f38f091c4176
[warp]: https://learn.microsoft.com/en-us/windows/win32/api/d3dcommon/ne-d3dcommon-d3d_driver_type
[loop]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L104-L148
[active]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L683-L694
[gfx]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/gfx.rs#L194-L222
[stage]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/rendering.rs#L203-L233
[scene]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/scene.rs#L1494-L1534
[hook]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L355-L430
[shell]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/events.rs#L1028-L1056
[delays]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app.rs#L196-L215
[primary]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/menubar/lifecycle.rs#L229-L277
[network]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/status.rs#L92-L114
[audio]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/status.rs#L305-L339
[uia]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/tray/native.rs#L110-L133
[tray]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/tray.rs#L96-L151
[hide]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/visibility.rs#L242-L275
[edge]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/edge_watch.rs#L214-L245
[near]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/edge_watch.rs#L20-L31
[full]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/visibility.rs#L607-L649
[interval]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app.rs#L268-L270
[clock]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/menubar/events.rs#L173-L187
[meter]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/menubar.rs#L116-L144
[tick]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/menubar/events.rs#L613-L676
[badge]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/app_badges.rs#L1-L37
[display]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/display_apps.rs#L27-L83
[mirror]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/mirrors.rs#L212-L269
[dpi]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/events.rs#L759-L791
[settings]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/settings/src-tauri/src/main.rs#L455-L493
[write]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/settings/src-tauri/src/main.rs#L62-L77
[link]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/dock_link.rs#L26-L47
[take]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/lifecycle.rs#L624-L669
[backup]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/taskbar.rs#L60-L107
[restore]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/taskbar.rs#L109-L145
[probe]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/guard.rs#L336-L379
[limits]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/guard.rs#L47-L54
[health]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/guard.rs#L138-L167
[resume]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/events.rs#L941-L997
[stats]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/muelle/src/data/stats.ts#L1-L7
[private]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/muelle/public/llms.txt#L5
[trim]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/rendering.rs#L585-L598
[empty]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/power.rs#L131-L136
[measure]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/scripts/measure.ps1#L16-L73
[search]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/search_worker.rs#L1-L3
[check]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/crates/muelle-shell/src/app_badges.rs#L90-L136
[move]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/events.rs#L101-L158
[enforce]: https://github.com/crafter-station/Muelle/blob/a7d8a99a2c4dad33764e89f19758f38f091c4176/apps/dock/src/app/events.rs#L899-L930
