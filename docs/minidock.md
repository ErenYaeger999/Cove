# MiniDock 给 Cove 的轻量化参考

[wang01116/MiniDock](https://github.com/wang01116/MiniDock) 用 C、Win32 和 GDI+ 绘制 Windows Dock 与可选顶部状态栏。截至 2026 年 12 月 12 日，最新稳定版为 [v2.9.3](https://github.com/wang01116/MiniDock/releases/tag/v2.9.3)，12 月 8 日发布，独立 EXE 为 783 KB，便携压缩包为 430 KB。

**把高频工作留给交互。** 仓库里的实现按屏幕刷新率[启动动画计时器](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L4296-L4316)，画面稳定后[停止计时并恢复计时精度](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L13861-L13862)。[窗口扫描与全屏检测](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L14244-L14247)仍定期运行。根据[本版更新记录](https://github.com/wang01116/MiniDock/releases/tag/v2.9.3)，回收站改为接收变更通知，合并 0.8 秒内的连续事件，再由后台进程查询，每分钟补查一次，避免主线程频繁遍历磁盘。

**数据边界。** [作者称](https://github.com/wang01116/MiniDock/blob/v2.9.3/README.md?plain=1#L164-L172)空闲工作集可降至个位数 MB，私有内存约 14–16 MB。标签中的[源码版本常量](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L39)仍写 1.7.4，且[工作集回收逻辑](https://github.com/wang01116/MiniDock/blob/v2.9.3/MiniDock-source/minidock.c#L13938)与说明有出入。未运行发行程序，无法确认这些数字适用于当前版本。

Cove 可优先验证两件事。鼠标移开后，动画应及时停止。连续删除文件时，图标状态可以稍迟更新，悬停和点击仍应立即响应。测试时分别记录静置与连续操作期间的私有提交量、工作集和 CPU 时间。
