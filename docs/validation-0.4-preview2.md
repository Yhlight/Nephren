# 0.4.0-preview.2 本地验证

2026-12-07（Asia/Shanghai）。源码提交 `92959f6eaf6ca46be2e16eca14f77e61177a1701`，分支 `codex/0.4-workspace-sessions`。构建时工作区干净。本页在执行后补记，最终包没有包含本页及其事后状态更新。

执行 `scripts/Build-Local.ps1`，未跳过回归；另执行了将警告视为错误的 Release 解决方案构建、真实安装模板检查及最终 ZIP 流式逐文件校验。

| 检查 | 实际结果 |
| --- | --- |
| 锁定依赖、Release 解决方案构建 | 通过，0 警告、0 错误 |
| Core 完整回归 | 107 项通过；新增原版扩展仅暂存、正确目标目录及显式提交检查 |
| WPF 完整回归 | 156 项通过；含本轮新增 10 项模板/原版场景及首批 12 项工作区场景 |
| 本机真实游戏模板检查 | 7 项通过，原版身份/头像、默认行为、两个不同城堡、草稿保留及显式复制通过 |
| 实际游戏目录保护 | `CustomLords`、`ExtendedLords`、`CustomMedia` 路径和内容哈希，以及读取二进制哈希前后一致 |
| Windows x64 自包含发布 | 通过，.NET 10.0.15 |
| 实际 ZIP 解压启动 | 10 项通过：首启、两类示例、帮助、恢复、配置、受保护配置、忽略恢复、领主库及键盘打开 |
| 最终 ZIP 清单 | 493 个非清单文件全部校验；覆盖全部内容，无重复条目，外部 SHA-256 与侧车及构建记录一致 |
| 自包含程序实际默认行为读取 | 29 位领主读取成功；鲍德温默认行为哈希与真实界面读取一致 |
| 本轮编译、重复解压中间副本 | `build/`、`validation/unpacked/`、`validation/candidate.zip` 已回收 |
| 远程推送、0.4 标签及更新源 | 未执行 |

## 本地产物

目录：`artifacts/local/Nephren-0.4.0-preview.2-local-20261207-042637/`。

- 可直接运行：`app/Nephren.exe`。
- ZIP：`Nephren-0.4.0-preview.2-win-x64-local.zip`，**68,259,542 字节**。
- 元数据：`local-build.json`、`app/build-info.json`、`validation/final-package-verification.json`。
- 日志及实包启动证据：`validation/`；最终流式校验没有再解压一份运行时。

ZIP SHA-256：

```text
D0B9549D665407C601D78C499741ED5E176E49BF82C1D0B92D7B46AA0DEFE5A6
```

受测源码清单指纹：`1E8E03DF22EE55E1076F6DF119DC1B2A7C7D9417899530526B1019F60436DF9B`。包内元数据标记 `dirty=false`、本地渠道、`remotePublished=false` 和全部执行结果。

## 真实安装与界面证据

`artifacts/0.4-preview.2-development/native-verified/` 保存 `native-templates.json`、默认参数表、正常城堡和紧凑城堡 PNG；该目录及 `native-verified.log` 对应最终功能源码。测试作品、配置和缓存位于隔离临时目录，没有保存到实际游戏用户目录。正常 1280×860 和紧凑 760×460 画面已复查；只读复制入口及当前标签可达，原信息栏偏好能恢复。最小窗口中的完整城堡会缩小显示，可放大和平移查看细节。

验证所用原生读取库 SHA-256 为 `FBCB93195FC7EFCA9BDAC5204852EFDD76F9818F59A6711750D77C9CEF2831E2`，托管读取程序集 SHA-256 为 `BC8B6A395F01D48557DB413600C8DD8D1FDFD3ABDF97BFBBB68A3C56B04FD789`。鲍德温默认行为快照 SHA-256 为 `FE7B9E292BE95A1BB5A8221C30195BC8AC944EBED59B8B28825B5715DF5AD7E0`。两份城堡分别记录不同哈希，未把同一画面冒充为两个模板。

自包含程序的附加读取结果见本地包目录的 `validation/native-published.json`。自动审批拒绝清理本次生成的 `artifacts/0.4-preview.2-development/published-native-temporary.json`，返回原因只有 `blocked by policy`；**91,182 字节**的临时默认数据因此保留在忽略的开发验证目录中，没有放入应用 ZIP，也未推送。成功构建自身的重复副本已经按上表回收。

## 验收边界

本轮覆盖原版查看、模板浏览与复制的交互和数据保护，没有进行游戏长局。干净 Windows、真实 DPI/跨屏、多作品异常恢复整轮、创建可视预览、主攻城器械 41/61 修正、任意独立文档统一及资源收敛仍按 [第二批范围](progress-0.4-preview2.md) 和 [后续计划](plan-0.4-workspace.md) 保留。

0.3 RC 标签仍指向 `921de9d9787f40879482487e55c33fe437ff13c8`；公开资产未替换。最终功能提交后仅补记文档，不改变受测源码、测试或脚本。
