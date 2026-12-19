# Cove 桌面效果与交互调研

这版优先解决桌面上看得见的四件事。玻璃在深浅背景上都应有轮廓，图标边缘应干净，静止的控件不应占着位置，全屏时应把整块屏幕交给内容。

## 玻璃怎样更像玻璃

| 场景 | 实现 | 取舍 |
| --- | --- | --- |
| 独立桌面 | Windows Composition 合成实时背景。液态模式对单层背景应用径向渐变遮罩，边缘清透，向中心逐渐模糊。支持时加 1.2 倍饱和度，保留壁纸颜色 | 可以透出移动的窗口。应用不接收背后窗口的像素，因此贴近边缘的几何折射只能近似 |
| 窗口预览 | 对本地壁纸用圆角矩形的距离与法线计算采样位置，做边缘偏折、轻微分色和由浅到深的模糊 | 只在壁纸、材质或尺寸变化时重做纹理。预览和桌面共用边缘、反光、阴影和图标布局 |
| 透明关闭、远程桌面或高对比度 | 增加底色不透明度，保留轮廓，纯色模式绕过背景效果 | 系统偏好优先，避免在透明不可用时让文字叠到杂乱背景上 |

[HostBackdropBrush](https://learn.microsoft.com/en-us/uwp/api/windows.ui.composition.compositor.createhostbackdropbrush) 由系统控制透明度并限制像素回读。Win32 窗口通过 [DWMWA_USE_HOSTBACKDROPBRUSH](https://learn.microsoft.com/en-us/windows/desktop/api/dwmapi/ne-dwmapi-dwmwindowattribute) 启用。微软的 [Composition 效果列表](https://learn.microsoft.com/en-us/windows/apps/develop/composition/composition-effects) 支持饱和度等效果，不能直接把任意位移着色器接在这条路径上。Cove 在一个宿主中合成过渡，按钮只画局部亮边与内阴影，减少[多层 Acrylic 叠加造成的视觉干扰](https://learn.microsoft.com/en-us/windows/apps/design/style/acrylic)。

[桌面任务栏液态玻璃实验](https://github.com/AlexVishnevsky/taskbar-liquid-glass) 通过持续捕获显示器来做真正的背景折射，需要处理递归采样和截图缺失。Cove 保持窗口内容由系统合成，避免常驻捕获。这意味着判断桌面实效时要看实时窗口，预览图只能展示预览路径。

[玻璃纹理](../src/ui/glass.rs) 在首帧之后预热快捷设置和外观页，壁纸换掉后丢弃旧任务。光带只跟随指针或开合动画更新。与 [Muelle](https://github.com/crafter-station/Muelle) 类似，Dock 的运动强调悬停放大。Cove 的点击和排序仍以图标静止时的格子为准，减少追着图标点的情况。

### 圆角和反光

旧实现叠加五层背景，移动窗口经过时，明暗交界处可能显出一圈圈台阶。新版只在一张小圆片上绘制透明度渐变，通过 [Composition 的遮罩和九宫格画刷](https://learn.microsoft.com/en-us/windows/apps/develop/composition/composition-brushes)保留四角、拉伸中央。Dock 边缘用 9.5 DIP 过渡，面板用 13.5 DIP。系统拒绝组合画刷时保留圆角模糊。

上沿左侧和下沿右侧各有光斑。鼠标移到最左或最右的图标上，亮边顺着同一段圆弧转向侧面。光斑画刷随画布复用，移动鼠标只改光心，关闭动画时保留静态轮廓。Dock 中间减少了浅色底，设置面板中心加厚底色以保证小字易读。

### 系统开始菜单

Windows 图标将 [SC_TASKLIST 命令](https://learn.microsoft.com/en-us/windows/win32/menurc/wm-syscommand)投递给本屏 Dock 窗口，交给系统默认窗口过程处理。启动与关闭无需模拟键盘输入。系统任务栏隐藏时，搜索界面可能获得焦点。验证时读取 [IAppVisibility](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iappvisibility) 报告的开始菜单可见性。Cove 顶栏左上角仍可锁屏和关机。

## 为什么圆形图标有白边

本机排查发现，部分 Shell 图标的半透明像素有颜色通道超过 Alpha 值。把这样的直通颜色当成预乘颜色混合，深色背景上会出现亮边。可对照 [Direct2D 的两种 Alpha 表示](https://learn.microsoft.com/en-us/windows/win32/direct2d/supported-pixel-formats-and-alpha-modes)。

[图标解码](../src/os/image.rs) 在裁剪前检查像素。出现明确超出覆盖率的颜色时，整张图只做一次预乘。完全透明的位置归零。已预乘的边缘保留原值，纯白的文字、猫脸和浏览器中心白环也保留。缩小时先在预乘空间按面积取平均，再由 Direct2D 插值。测试包含透明像素带白色、半透明、内部纯白、重复归一化与不同尺寸。实际安装图标只在本机手动检查，不放进包里。

回收站使用 [Windows 的空桶与满桶资源](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-shstockiconid)。收到 [Shell 变化通知](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shchangenotifyregister) 后在工作线程通过 [SHQueryRecycleBinW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shqueryrecyclebinw) 读取汇总数量，定时复核。查询失败保留上次状态。无需枚举已删除文件。

## 什么时候应该让出位置

- [YASB 媒体小组件](https://github.com/amnweb/yasb/wiki/%28Widget%29-Media) 提供 `hide_empty`。Cove 在无有效曲名、停止、结束、切换中或系统标为视频、图片时移除整个胶囊，包括点击区域。曲目暂停时保留继续播放入口。没有声明媒体类型的播放器只能依据状态和标题判断，可能包含浏览器中的其他音频。
- [Lively](https://github.com/lively-community/lively) 在全屏应用运行时暂停壁纸。Cove 按屏幕关闭顶栏、Dock、背景、点击层、预览卡片和面板，暂停边缘和热角触发。全屏退出后按之前的常显或自动隐藏偏好恢复。不会重新弹出已经关掉的面板。
- 普通最大化和全屏需要分开处理。微软说明 [GetWindowRect 可能包含不可见的缩放边框](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect)。Cove 优先看 DWM 可见边框，再比对客户区与显示器物理边界，容许 2 个物理像素的舍入偏差。最小化、被系统隐藏、桌面和穿透浮层都不参与判断。保留已登记窗口化游戏的额外规则。

## 值得再试的功能

| 优先级 | 启发 | Cove 可用的方式 |
| --- | --- | --- |
| 高 | [TranslucentTB 的状态外观](https://github.com/TranslucentTB/TranslucentTB) | 按屏独立配置桌面和最大化窗口下的材质。桌面突出壁纸，文字密集窗口前加厚磨砂。全屏规则始终优先 |
| 中 | [Seelen UI 的布局、主题和部件](https://github.com/eythaann/Seelen-UI) | 给每块显示器保存一套顶栏项目和顺序，副屏可只留时钟、音量与电量 |
| 中 | [YASB 媒体控件](https://github.com/amnweb/yasb/wiki/%28Widget%29-Media) | 指针停留时再展开封面与进度，平时不增加胶囊宽度。先验证长歌名和小屏可读性 |

这三项是调研建议，当前版本没有增加这些开关。它们可以独立验证，不影响现有设置和交互。
