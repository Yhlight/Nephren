# 0.2.0-preview.6 发布基线

本文保留 preview.6 的工程基线与历史产物路径。当前版本见 README；通用发布脚本按项目版本生成独立目录。

preview.12 起，当前源码与预览版发布于 [Yhlight/Nephren](https://github.com/Yhlight/Nephren)，采用 MIT。原过时私有仓库改名归档，当前仓库保留本地开发提交及标签。以下 preview.6 的「远程尚未配置」是历史状态。远程 CI 仍以对应提交的 [Actions](https://github.com/Yhlight/Nephren/actions) 实际结果为准，发布包中的验证结果描述该包构建所在环境。

本版建立源码与发布包的对应关系。编辑器功能沿用 preview.5；媒体性能、历史容量和音频编码校验属于后续开发批次。

## Git 与版本

`v0.2.0-preview.5-baseline` 保留首次纳入 Git 的原始源码。本批在 `codex/release-baseline` 分支提交，完整验证通过后标记 `v0.2.0-preview.6`。本地提交沿用现有 Git 身份；远程仓库尚未配置，CI 的远程执行状态不属于本机验证结果。

正式包要求干净的工作区。程序集产品版本为 `版本+完整提交号`，包内 `build-info.json` 记录同一提交、分支、SDK、实际运行时、构建时间及检查结果。构建时间使用 UTC。ZIP 时间戳等因素可能导致重新构建的 ZIP 哈希不同，本流程不承诺逐字节重现。

## 构建

需要 Windows、Git、PowerShell 7.2 或更新版本，以及 SDK **10.0.115**。`global.json` 禁止自动选择其他 SDK。四个正式工程的 `packages.lock.json` 同时覆盖常规目标和 win-x64 依赖图；发布运行时固定为 10.0.15。WPF 生成的临时工程不另生成锁文件。

```powershell
# 未提交的改动也可运行：锁定还原、构建、两套回归及发布依赖还原。
pwsh -NoProfile -File scripts/Build-Release.ps1 -VerifyOnly

# 干净提交上运行：继续发布、打包、解压启动和完整性核对。
pwsh -NoProfile -File scripts/Build-Release.ps1

# 可选：在同一次验证中，对照已验证旧包的 Core 实现；性能数据进入日志和 build-info.json。
pwsh -NoProfile -File scripts/Build-Release.ps1 -BaselineCoreAssembly artifacts/Nephren-0.2.0-preview.6-win-x64/Nephren.Core.dll
```

脚本把警告视为失败，检查还原期间锁文件未变化，并在结束前再次核对提交和工作区。任一步失败都保留 `artifacts/.release-<运行ID>/validation` 的日志；同名历史产物会被拒绝覆盖。

成功后的路径为：

- `artifacts/Nephren-0.2.0-preview.6-win-x64/Nephren.exe`
- `artifacts/Nephren-0.2.0-preview.6-win-x64.zip`
- `artifacts/Nephren-0.2.0-preview.6-win-x64.zip.sha256`
- `artifacts/Nephren-0.2.0-preview.6-win-x64-validation/`

## 包验证与手动测试

脚本要求核心和 WPF 回归正常退出且报告通过用例，并核对程序、运行时、文档、样例与运行时许可。随后将实际 ZIP 解压到隔离目录，启动自包含 EXE，分别验证离线首启、行为样例与蓝图样例。测试使用独立设置和数据目录，通过 Windows UI Automation 确认窗口及样例标题出现，正常关闭后核对样例未变化、未安装游戏数据。它不代替完整鼠标工作流或游戏对局验收。

最终 `SHA256SUMS.txt` 覆盖包内其余全部文件，包括 `build-info.json`；该清单不包含自身。ZIP 的哈希在包旁单独提供。可用以下命令核对解压目录及程序集版本：

```powershell
pwsh -NoProfile -File scripts/Test-ReleasePackage.ps1 -PackageDirectory artifacts/Nephren-0.2.0-preview.6-win-x64
Get-FileHash artifacts/Nephren-0.2.0-preview.6-win-x64.zip -Algorithm SHA256
```

测试编辑器时完整解压 ZIP，再双击其中的 `Nephren.exe`。在程序中按 Ctrl+O 同时选择 `samples` 内的两份示例，点击“检查”，测试编辑、撤销、另存副本和蓝图窗口。正常启动使用用户原有设置；自动包验证使用的隔离配置不会被带入交付包。

兼容性信息沿用游戏 V2.8.2（Build 24816905）和编辑器 V1.11（Build 24595650）的已记录基线。此次发布流程不会重新验证游戏对局、多人、Extreme、干净 Windows 或跨显示器 DPI，因此元数据将兼容性重新验证标记为 false。

## CI

Windows 工作流安装 `global.json` 指定的 SDK，调用同一发布脚本，并上传 ZIP、校验文件、构建信息和日志。只有远程工作流实际完成后，才能将远程 CI 标为通过；本机运行成功仅说明当前机器上的结果。
