# 构建产物清理

使用 PowerShell 7.2 或更新版本，在仓库根目录运行：

```powershell
# 仅预览，不删除；报告包含每项目标、容量、保留原因及版本。
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -ReportPath artifacts/cleanup/plan.json

# 执行默认方案，逐文件核对归档，记录实际删除结果。
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -Apply -ReportPath artifacts/cleanup/applied.json

# 使用 PowerShell 的 WhatIf 再核对执行目标。
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -Apply -WhatIf
```

默认只整理超过 24 小时的已知构建产物：发布临时目录中的应用、ZIP 和解压副本，本地编译输出、启动测试解压目录和中间 ZIP，以及有保留归档的旧应用/验收目录。预览核对 ZIP 散列、文件清单和尺寸；执行删除前再核对每个文件内容及目录是否发生变化。修改过的文件、清单外附件、缺少校验文件、损坏 ZIP、目录链接和正在使用的目标会保留或跳过，并在报告中说明。

临时验收包只回收其中的 `application` 和 `runner` 运行时副本，嵌套的 `validation`、人工记录、基线和说明继续保留；正式旧验收目录只有与保留 ZIP 逐文件相同时才可回收，记录仍可从 ZIP 查阅。

保留正式 ZIP 及其校验文件、验证日志、截图、研究输入、未知目录和 Git 备份；保留当前源码版本、RC 策略和前版、发布脚本指定基线、最近两个版本及最近两个本地构建的应用。独立归档仍可用于重新解压旧版本。

`-KeepVersion` 可额外保护指定版本，`-KeepLatest` 和 `-KeepLocalBuilds` 调整保留数量，`-MinimumAgeHours` 调整时间窗口。额外保护旧包示例：

```powershell
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -KeepVersion '0.3.0-preview.7' -Apply
```

脚本限定在明确指定的 artifacts 目录内操作，使用原生 PowerShell 删除，并在删除前重新核对绝对路径和链接。不要手动修改清理报告来扩大范围；执行时会重新生成计划。`scripts/Test-ArtifactCleanup.ps1` 使用独立临时夹具测试边界，已接入 Windows CI。

`Build-Release.ps1` 和 `Build-Local.ps1` 成功后回收本轮的重复解压/编译内容；自更新测试成功后回收私有测试安装副本。交付包和验证证据保留，失败现场保留。需要完整现场时使用 `-KeepIntermediates`；单独运行自更新脚本可使用 `-KeepFixture`。

## 0.4：失败构建、日志与运行缓存

失败本地构建默认保留。需要回收旧失败构建时显式添加 `-IncludeFailedLocalBuilds`：仅识别带 `validation/source-files.sha256` 的标准本地构建目录，保留最近两份失败目录的完整内容；较旧目录仅选 `build`、`validation/unpacked` 和 `validation/candidate.zip`，仍受 24 小时、活动进程、链接和执行前重新核验约束。未封包的 `app`、源码清单、日志、截图、用户输入与其他未知内容保留。`-KeepFailedLocalBuilds` 可增加保留数量。

```powershell
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -IncludeFailedLocalBuilds -ReportPath artifacts/cleanup/failed-plan.json
pwsh -NoProfile -File scripts/Clean-Artifacts.ps1 -IncludeFailedLocalBuilds -Apply -ReportPath artifacts/cleanup/failed-applied.json
```

如果执行被工具审批拦截，可在本机终端执行同样命令；先读计划，再加 `-Apply`。没有候选内容时应正常返回 0 字节，不报错。近期产物等待时间窗口，不用降低保护来凑清理容量。已公开 ZIP、校验文件和测试证据不自动过期删除；GitHub Actions 工作流产物保留 14 天，正式 Release 资产单独保留。

运行日志每文件最多约 2 MiB，默认保留五份；不因发布删除用户日志。程序内「设置 → 存储空间」分别预览工作副本/历史和独立文档缓存，使用既有租约、续接引用、原始输入及持久撤销保护，只清无引用内容块或符合条件的已保存缓存。未保存草稿、当前标签、续接记录、未来格式、未知和损坏证据保留。配置原始备份和完整作品备份不自动删除。artifacts 清理脚本不操作 `%LOCALAPPDATA%`、游戏目录或用户作品。
