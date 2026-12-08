# CI 执行与发布

2026-12-08 重写。验证默认固定 `windows-2022`，手动触发可选 `windows-2025`；不依赖滚动的 windows-latest。GitHub 分配 runner 发生在脚本执行之前，换镜像并不保证解决服务端排队。新提交/手动重跑按分支取消旧的验证，发布流程保持串行且不自动互相取消。

## 可见阶段与保护

Windows 工作流直接依次调用 Prepare、Safety、Restore、Build、Core、Desktop、Package、Smoke、Repeat、Update、Seal、Acceptance、Complete。每一阶段都有 Actions 步骤超时，外部命令另有本地超时、实时 stdout/stderr、退出码与 PASS 数量记录；超时终止所属进程树。进程启动失败、非零退出、无通过用例、乱序阶段或来源变化均停止，不接受为成功。

`ci-state.json` 记录版本、提交、源码指纹、已完成阶段、计时及失败原因，写入运行目录并在完成后随日志保留。阶段间要求同一干净源码，包不覆盖历史产物；失败保留现场，成功才上传发布资产。实际 ZIP 启动、20 次鼠标交互、公开基线自更新和验收包均保留。运行目录包含 run_id/attempt，避免重跑复用旧状态；半成品不能跳步补成发布。

`Build-Release.ps1` 保留原本入口，转调同一个执行器，不再维护另一套构建逻辑：

```powershell
./scripts/Build-Release.ps1
./scripts/Build-Release.ps1 -VerifyOnly
# 已存在同版本产物时，另用 artifacts 内的新目录，不覆盖旧包。
./scripts/Build-Release.ps1 -OutputRoot artifacts/ci-local-check
```

分步排障时先使用新的 `artifacts/ci-数字-数字` RunDirectory 运行 Prepare，再按顺序运行各阶段。状态文件和日志供核对，不能通过修改它们跳过检查。

## 调度与发布

手动选择另一 Windows 镜像：

```powershell
gh workflow run windows.yml --ref main -f runner=windows-2025
```

默认 2022 队列不可用时可使用该选项；先取消不再需要的旧验证，不反复创建同一队列的重复任务。排队时尚无构建结果，不能写成脚本失败或验证成功。

发布流程从成功 main 验证任务下载资产，复核版本/提交、ZIP 校验、必须的回归和 tag；说明文件也从受测提交读取。随后上传完整草稿并公开 prerelease，不覆盖已有版本。更新索引使用跨平台 .NET CLI 和 PowerShell，在 `ubuntu-24.04` 执行，减少 Windows 队列依赖。

自动回归 `Test-CIPipeline.ps1` 验证实时双流日志/退出状态、超时子进程终止和拒绝无状态阶段。Actions 保留成功/失败证据 14 天，公开 Release 资产独立保留。队列、远程构建、发布及下载核验都以各自真实结果为准，本地测试不替代远程成功。

重写后最终提交已完成本地独立分阶段全流程、远程 Windows 全流程、独立发布、Linux 更新索引和公开资产重新下载核验。具体任务、版本、计数与 SHA-256 见[0.4 RC 发布验证记录](validation-0.4-rc1.md)。
