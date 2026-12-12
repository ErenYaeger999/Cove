# Atrium Desktop v3.2.0 的 Dock 设计研究

最值得借鉴的是悬停时图标如何让位，以及桌面静止后哪些绘制可以停下。以下依据 [v3.2.0 发布版][release]的源码和作者记录，未在本机运行。截图可对照 [项目封面][hero]、[液态与磨砂][material]、[图标放大与名称提示][bar]。

## 玻璃的厚度从哪里来

液态和磨砂共用着色器。玻璃中央保留较稳定的背景，靠近边缘才沿轮廓法线改变采样位置。清晰部分把红、绿、蓝三个通道稍微错开，模糊部分从低分辨率纹理取中心及周围四点。两者混合后再调饱和度、叠色、加迎光面的细亮边和内侧柔光。背光面在深底上保留一点阴影，亮底上减弱，避免出现灰边。按下时，涟漪直接扭曲背景。[采样与外阴影，第 198–245 行][sample] · [折射与光照，第 247–307 行][light]

对 Dock 原型，先在文字密集的窗口前比较两种效果。保留模糊和方向性高光，再逐步增加折射。观察图标轮廓是否清楚，以及拖动下层窗口时视线会不会被彩边带走。

## 连续轮廓和悬停让位

Atrium 让直边和圆角交界处的切线、曲率及曲率随弧长的变化率连续，称为 G3。几何边界决定像素覆盖率，折射另用近似距离。嵌套面板按内缩量减小圆角，维持相近的边距。设置页部分照片和子内容仍用折线裁剪，不能把解析轮廓的性质推广到全部界面。[几何实现，第 55–105 行][shape] · [适用范围与验证，第 93–110 行][geometry]

放大时，先沿整排图标建立以指针为中心的平滑坐标变换，再按每个格子左右端点变换后的距离计算倍率。这样相邻图标会自然让开，远端图标恢复原宽。玻璃是否随之隆起可以单独控制，默认关闭。[波形与映射，第 18–63 行][wave] · [悬停开关，第 55–58 行][hover]

悬停反馈按实际经过的时间逐渐逼近目标，弹簧改向时保留当前位置和速度。首次悬停等待 450 ms 才显示窗口预览，预览已打开时换应用只等 60 ms，离开后留 320 ms 供指针移动到缩略图。可以用快速扫过、停下、反向和斜移到预览四个动作检查是否误触或导致预览提前消失。[运动实现，第 29–89 行][motion] · [窗口预览，第 225 行][preview]

## 如何控制重绘成本

渲染循环检查背景、场景、时钟文字、字色与未结束的动画。没有变化时可以跳过提交，另有约两秒的刷新兜底。只有音乐律动变化时，提交间隔下限为 13 ms。小组件还能改用静态壁纸，减少实时捕获。这些机制仍会产生唤醒和判断开销。[刷新兜底，第 26 行][stale] · [提交条件，第 477–523 行][present] · [音乐限频，第 18–23 行][music] · [小组件背景，第 107 行][widget]

**目标与实测要分开看。** 作者把弹窗绘制不超过 4 ms、动画最长帧间隔不超过 20 ms 列为验收目标，日志中仍有超时。作者测得的约 0.4 ms 每帧只涵盖软件绘制探针里的 20 个变长填充。评估完整 Dock 时，应分别记录静置、连续悬停和背后播放视频时的进程内存、CPU、GPU 与帧间隔。[帧预算，第 174–178 行][budget] · [局部实测，第 110 行][probe]

## 可读性与实机边界

时钟和应用区分别判断底色。亮度超过 0.50 才换深字，低于 0.42 才换浅字，中间保留原色，减少背景移动时的闪烁。规范提出文字对比度 4.5∶1 和扩大点击区的目标。仍需用局部明暗反差大的壁纸检查细字，并独立测试键盘焦点、系统高对比度和减少动画模式。[取样，第 41–60 行][ink] · [点击区与对比度，第 235–266 行][access]

该版列出多屏选项，但作者仍将多显示器、HDR、高刷新率、睡眠唤醒和稳定版 Windows 11 列为待验证项。部分使用 DXGI 桌面复制的远控和录屏软件默认看不到栏，兼容模式会让玻璃改为映出壁纸。验证时要对照本机和远程端的画面。[版本限制，第 196–203 行][limits]

[release]: https://github.com/wynter-yaxley/atrium-desktop/releases/tag/v3.2.0
[hero]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/images/readme/hero.jpg
[material]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/images/readme/material.jpg
[bar]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/images/readme/bar.jpg
[sample]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L198-L245
[light]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L247-L307
[shape]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/shaders/glass.hlsl#L55-L105
[geometry]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/DESIGN.md?plain=1#L93-L110
[wave]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/hover_wave.cpp#L18-L63
[hover]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/SETTINGS-PROTOCOL.md?plain=1#L55-L58
[motion]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/motion.h#L29-L89
[preview]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/DESIGN.md?plain=1#L225
[stale]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/bar_render.cpp#L26
[present]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/bar_render.cpp#L477-L523
[music]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/render/music_bars.h#L18-L23
[widget]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/SETTINGS-PROTOCOL.md?plain=1#L107
[budget]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/DESIGN.md?plain=1#L174-L178
[probe]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/DESIGN.md?plain=1#L110
[ink]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/native/core/bar_render.cpp#L41-L60
[access]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/docs/DESIGN.md?plain=1#L235-L266
[limits]: https://github.com/wynter-yaxley/atrium-desktop/blob/v3.2.0/README.md?plain=1#L196-L203
