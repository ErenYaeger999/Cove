# 版本管理与发布

Cove 在 UI 目录中使用独立 Git 历史，初始分支为 `codex/cove`。本地开发、打包和打标签均不需要远端。外层目录可能属于其他仓库，提交前运行 `git rev-parse --show-toplevel`，确认当前根目录为 UI。不要从外层仓库把 UI 误加为嵌套仓库。

## 版本规则

- `Directory.Build.props` 中的 Version 是构建版本的唯一来源，写入程序集、包名和帮助面板。版本标签在同一版本号前加 `v`，例如 `v0.1.0-preview.1`。构建产物的信息版本附带源码提交号，便于回查。
- 预览期使用 `0.次版本.修订号-preview.序号`。同一功能范围内迭代增加预览序号。扩大功能范围增加次版本，已发布版本的兼容修复增加修订号。保留旧标签和旧包，修正后发布新编号。
- 单个功能、修复、性能变化与文档按职责提交。提交说明写清可观察结果。项目尚无远端，不自动推送、上传发布包或创建线上 Release。
- `global.json` 选择 .NET 10 SDK，`src/packages.lock.json` 锁定项目依赖。不同 SDK 补丁可能携带不同运行时。复测需同时记录 SDK、运行时、OS、版本和提交号。

## 发布清单

1. 更新版本、README 与 CHANGELOG。检查上次标签后的差异，按需补充设计说明和测试。Git 工作区不应包含用户壁纸、截图、基准原始数据或本机路径。
2. 从项目根目录执行 `pwsh -NoProfile -File .\build.ps1 -Test -Publish`。改动视觉或交互时加 `-Render` 并检查本地截图。更改调度或资源管理时重新运行 `tools/Benchmark.ps1`。
3. 提交代码和文档后运行 `git diff --check` 及 `git status --short`。运行 `pwsh -NoProfile -File .\build.ps1 -Package`，脚本复测源码，用新目录发布，随包放入运行时声明和文档，计算 SHA-256 并解压运行 `Cove.exe --test`。
4. 在 `.local/releases/` 对应时间目录检查 ZIP 和同名 `.sha256`。PowerShell 的 `Get-FileHash -Algorithm SHA256` 可验证内容。确认自测通过后建立带说明的 Git 标签，再核对 HEAD、标签和程序信息版本。SHA-256 只用于比对文件内容，当前本地预览未做代码签名。
5. 回看旧版本可使用 `git show v0.1.0-preview.1:README.md`。需要同时试用旧版时，解压之前留存的 ZIP 到单独目录即可，无需重置当前代码。

便携包附带 Markdown 文档，文档中的源码路径以同标签的源码仓库为准。打包目录不包含开发环境、源码树、基准原始数据或预览截图。
