# 发布验收记录

当前源码 **0.3.0-preview.7** 见 [蓝图选择管理与施工审阅](preview0307-validation.md)，[preview.6 交互补漏与验证](preview0306-validation.md)、[preview.5 蓝图交互与步号性能](preview0305-validation.md) 和 [preview.2 按键、条纹与悬浮步号](preview0302-validation.md) 保留历史记录，[0.3.0-preview.1 更新与蓝图显示](preview0301-validation.md)、[rc.3 头像、恢复与资源建筑](rc3-validation.md)、[rc.2 直接展开与字段研究](rc2-validation.md)、[rc.1 工作流与冻结范围](rc1-validation.md) 保留历史记录，前版见 [preview.15 可靠性与环境验收](preview15-validation.md)，新用户见 [快速开始](getting-started.md) 及 [安装、更新与回退](updating-and-recovery.md)。[preview.14 领主排序](preview14-validation.md)、[preview.13 恢复批量处理](preview13-validation.md)、[preview.12 配置保护](preview12-validation.md)、[preview.11 恢复与备份](preview11-validation.md)、[preview.10 公开使用与排障](preview10-validation.md)、[preview.9 蓝图复制粘贴](preview9-validation.md)、[preview.8 存储治理](preview8-validation.md) 和 [preview.7 后台操作、音频与性能](preview7-validation.md) 保留各批记录。构建、Git 基线和包验证见 [发布基线说明](release-baseline.md)，实际运行结果记录在包内 `build-info.json`、包旁验证日志及验收包 `validation`。下面保留 0.1.2 的历史验收，不能代替新版本验证。

## 0.1.2 候选版历史记录

完整解压 Windows x64 ZIP 后，从解压目录运行 `Nephren.exe`。包内自带 .NET 10 桌面运行时。直接导入 WAV 可离线使用，FFmpeg 仅用于其他音频格式的转换。游戏安装用于读取原版模板与素材，官方 AI 编辑器的头像边框可选。

用 `Ctrl+O` 同时打开 `samples/IndustryDemo.lordjson` 和 `samples/IndustryDemo.aivjson`，再点「检查」。这对自建样例包含农场空槽回绕、面包房缺项和沥青供给提示，适合验证定位、编辑、保存和输出流程。

## 验证范围

| 项目 | 本轮验证 |
| --- | --- |
| 隔离首启 | 在 Windows 11 x64 Build 26200 上使用临时配置和数据目录，并在测试进程中隔离 Steam 注册表发现与 FFmpeg PATH。覆盖无游戏、无官方编辑器和无 FFmpeg 的路径。 |
| 离线工作流 | 打开行为和蓝图、用 Enter 跳到提示的步骤、用 `Ctrl+1` / `Ctrl+2` 切换、分别用 `Ctrl+S` 保存。验证离线输出、领主 ZIP 往返、直接导入 WAV 和合成 Steam 安装路径迁移。 |
| 缩放和小窗口 | 在 150% DPI 下验证 760 × 460 的主窗口和 460 × 360 的头像窗口。覆盖头像画布可用性、6400% 缩放、平移、单像素擦除和透明 PNG 重开。尺寸使用 WPF 的逻辑单位。 |
| 文件回归 | 验证部署冲突和恢复、AIC/AIV 无损往返、产业预览和随包示例。复测 376 份新版及 402 份旧版蓝图的往返。 |
| 发布内容 | 组包使用程序与依赖、文档和自建样例。.NET 与 Windows Desktop 运行时许可随包放入 `licenses/`。 |

产业规则的静态核验基线为游戏 V2.8.2（Steam Build 24816905）及官方编辑器 V1.11（Steam Build 24595650）。当前主机具备 WPF 的测试环境。独立的干净 Windows 环境、跨显示器 DPI 切换和实际对局仍待验收。

## rc.2 编辑流程调整

- 头像入口移至领主库。导入图片在像素画布上摆放，确认后直接编辑，撤销可恢复导入前的像素。
- 领主选项的说明聚焦用途。尚待确认的对局效果保留简短标注。
- 从领主库打开领主或其中的行为配置，会同步载入文件列表里的第一张蓝图。

## rc.3 保存和领主管理

- 在「领主配置」和「城堡蓝图」右上角保存。新蓝图沿用当前打开的领主，重名时自动编号。切换领主库的选中项可浏览其他文件，保存目标仍显示在编辑页标题下。
- 右键自定义领主可删除。领主库的「已删除」可恢复配置、蓝图、头像及媒体。恢复遇到同名目录时会保留现有内容并提示处理冲突。
- 小窗口中展开领主库后，蓝图属性面板默认折叠，可按需展开。

## 重跑离线回归和发布

```powershell
dotnet run --project tests/Nephren.Regression -c Release
dotnet publish src/Nephren.Desktop -c Release -r win-x64 --self-contained true -p:DebugType=None -p:CopyOutputSymbolsToPublishDirectory=false --artifacts-path artifacts/build -o artifacts/Nephren-win-x64
```
