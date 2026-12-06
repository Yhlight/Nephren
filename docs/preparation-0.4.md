# 0.4 准备阶段

状态快照：2026-12-07 05:18（Asia/Shanghai），**准备阶段已完成，当时批次 1 功能实现尚未开始。** 范围是开发计划的批次 0：固定基线、整理入口与状态、建立可重复观察和后续回归清单、确定首批边界。本页保留准备阶段历史证据，不把观察当成 0.4 功能验收；此后的首批实现及验证见 [开发记录](progress-0.4-preview1.md)。

## 基线与复跑

- 发布基线：`v0.3.0-rc.1` / `921de9d9787f40879482487e55c33fe437ff13c8`；公开包与远程 CI 证据见 [RC 发布记录](release-validation-030rc1.md)。
- 本阶段不修改 `src/`、项目版本、游戏文件格式或现有恢复格式，也不重新制作 RC 包。
- 新增的观察程序位于回归项目中，通过独立参数启动，不加入普通通过用例集合；原有通过回归与未达目标分开计数。
- 测试作品、配置、缓存全部位于新建的临时目录。每项观察比较模拟游戏目录的完整路径集合与文件内容哈希；此目录只能由 fixture 初始化，观察动作不能写入。
- 不解压新的运行时副本，不生成自包含发布包。日志和 JSON 默认进入唯一的 `artifacts/0.4-preparation/<时间-随机标识>/`。

```powershell
# 锁定依赖还原、零警告构建、完整 Core/WPF 回归、独立行为观察
./scripts/Measure-WorkspaceBaseline.ps1

# 只复跑构建和观察；不代表再次运行过完整回归
./scripts/Measure-WorkspaceBaseline.ps1 -SkipRegression
```

脚本返回成功仅表示执行及文件保护检查成功。`workspace-observations.json` 的 `target-not-met` 表示已观察到与 0.4 目标不一致，不会转写成 PASS；无法执行的真实安装、原生模板、原生弹窗、视觉/DPI 与游戏场景单独列在 `notExecuted`。运行时来源是否仍等于 RC，由结果中的 `runtimeChangedFromRc` 明确记录。

## 已定位的打开、保存与替换入口

下表是 RC 源码调用路径清单。后续迁移按入口核对，不能只修复领主头像的双击事件。

| 入口 | 当前主要调用路径 | 0.4 迁移要求 |
| --- | --- | --- |
| 领主库单击、搜索、筛选 | `LibrarySelectionChanged` / `FilterLibrary` | 浏览对象与激活作品分别表示；不切换或提交当前作品 |
| 头像双击、Enter、领主右键打开 | `OpenLibraryLord → OpenLordFiles` | 打开/激活已有会话；保留请求栏目；不调用离开确认 |
| 文件列表双击、Enter、打开所选按钮 | `OpenLibraryFile` | 根据资源类型区分已有文件、只读模板和显式复制；同一作品已有文件路径不得退化 |
| 行为文件与行为模板 | `OpenLordFiles(entry, file)`；`OpenDefaultLord` | 已有文件只激活；原版查看不通过 `AddDocument` 创建编辑副本 |
| 原版城堡模板 | `OpenLibraryFile → PrepareWorkspaceSnapshot → AddDocument`，或 `SetCastle` | 新增只读查看路径；显式复制才增加作品文件 |
| 主窗口打开按钮、Ctrl+O | `OpenDialog → OpenPaths` | 用统一打开请求解析来源、作品归属、目标栏目与模式 |
| 启动参数打开 | `OpenStartupFile → OpenPaths` | 与文件对话框保持相同解析与重复打开规则 |
| 主窗口与独立蓝图窗口拖入文件 | `WindowDrop → OpenPaths` | 明确来源窗口及打开目标；不得误替换另一作品 |
| 工作区内切换文件 | `OpenWorkspaceFile → WorkspaceWorkflow.SelectFile` | 保留原始草稿、选区与视图；不进入全作品 Prepare |
| 总览文件行、文件右键、打开独立窗口 | `WorkspaceFileCommand` / `ExecuteLibraryFileCommand` | 命令携带作品及文件身份，不能重新猜测当前对象 |
| 新建行为、蓝图、导入文件到作品 | `AddBehavior` / `NewCastleClick` / `ImportWorkspaceFile` | 属于显式编辑命令，仍要产生新增状态；目标固定到发起作品 |
| 新建领主、克隆当前/所选领主、离线示例 | `NewLordClick` / `CloneCurrentWorkspace` / `CloneCustomClick` / `OpenDemoWorkspace` | 创建新的独立会话，已有草稿继续保留 |
| 导入领主 ZIP | `ImportLordBundle` | 预览、冲突选择与实际导入分开；导入后打开新会话，不隐式关闭 A |
| 恢复中心、历史、备份、已删除领主 | `ShowRecoveryFromAsync` / `RestoreSelectedLord` / `RestoreHistoricalFile` | 查看无副作用；恢复到新会话或指定文件；继续保护已有活动会话 |
| 总览重新载入、领主库刷新 | `OverviewCommand("reload")` / `RefreshWorkspaceLibrary` | 刷新列表不关闭草稿；显式重新载入只处理对应作品 |
| 顶栏/行为页/蓝图页保存、Ctrl+S | `SaveWorkspace` / `Save` | 保存当前作品；独立窗口保存固定的所属作品 |
| 另存、ZIP、部署 | `SaveWorkspaceFileAs` / `ExportCurrentWorkspace` / `DeployClick` | 使用指定作品/文件及快照；异步完成后不能改用新激活对象 |
| 独立蓝图窗口保存、撤销、重做 | `ExecuteBlueprintCommand` | 固定绑定作品/文件；主窗口切到 B 后仍操作 A |
| 关闭程序、安装更新、改全局数据目录、删除作品 | `WindowClosing` / `InstallPreparedUpdate` / `ShowSettingsAsync` / `DeleteLordClick` | 分清退出汇总、全局迁移及破坏性关闭；保留适用的确认，不机械删除所有保护 |

源文件主要为 [MainWindow.xaml.cs](../src/Nephren.Desktop/MainWindow.xaml.cs)、[Workspace](../src/Nephren.Desktop/MainWindow.Workspace.cs)、[Context](../src/Nephren.Desktop/MainWindow.Context.cs)、[Recovery](../src/Nephren.Desktop/MainWindow.Recovery.cs)、[LibraryRecovery](../src/Nephren.Desktop/MainWindow.LibraryRecovery.cs)、[BlueprintWindow](../src/Nephren.Desktop/MainWindow.BlueprintWindow.cs)、[Support](../src/Nephren.Desktop/MainWindow.Support.cs)、[Updates](../src/Nephren.Desktop/MainWindow.Updates.cs)。方法名用于定位，是否已经迁移必须由后续提交及场景结果证明。

## 观察场景与证据边界

独立观察入口运行以下八项；实际结果另存 JSON，不在此预填通过。

| 观察 ID | 关联反馈 | 覆盖内容 | 不能由此证明的内容 |
| --- | --- | --- | --- |
| NAV-CASTLE | V04-NAV-01 | 冷窗口预选蓝图，经过实际 WPF 领主打开处理后读取最终栏目 | 原生鼠标双击事件及真实素材加载 |
| NAV-BEHAVIOR | V04-NAV-01 | 冷窗口预选行为，经过相同打开处理读取最终栏目 | 所有原版/扩展分支均相同 |
| LEAVE-DRAFT | V04-WS-01 | 使用真实编辑桥及 Workflow，记录有无要求保存决策；取消保留原文 | 原生弹窗自动操作、A/B UI 已可共存 |
| LOCAL-FILE-DRAFT | V04-WS-01 | 经 `OpenLibraryFile` 往返打开同作品的已有蓝图和行为，保留无效输入 | 原版模板及跨作品也没有保存打断 |
| BUILTIN-IDENTITY | V04-UX-02 | 离线鲍德温扩展，比较库中文身份和当前作品身份 | 默认行为、安装素材头像是否成功加载 |
| CREATE-PREVIEWS | V04-UX-01 | 创建窗口实际控件树中现有图片/蓝图预览表面 | 最终视觉及未来其他预览实现的正确性 |
| SIEGE-CONTEXT | V04-DATA-01 | 主攻城器械目录是否含 41/61 | 游戏战斗表现及蓝图塔防编辑完整性 |
| CORE-SESSION-ISOLATION | V04-WS-01 | 两个现有 Core 会话的原始草稿与工作文档独立 | UI 多作品管理、退出汇总、恢复及独立窗口归属 |

其中创建预览检查属于旧界面结构观察，后续预览实现变更时应以用户能看到选择结果的行为验收替换，不固定要求必须使用某个 WPF 控件。七张用户截图及完整问题描述仍保留在 [需求记录](roadmap-0.4.md)。

原版默认行为、头像与两个城堡模板的连续查看需要真实安装读取，当前离线观察不能代替它们。其实际交互复现及无写入核验列为批次 2 的入口任务；不把源码推断写成已完成交互验证。

## 实际执行结果

2026-12-07 05:18（北京时间）完成 `Measure-WorkspaceBaseline.ps1` 的完整运行；没有使用 `-SkipRegression`。源码检出提交为 `6a314c7`，当时含本次未提交的测试基础设施，具体受测源码清单另行记录。`src/`、SDK、公共构建属性和解决方案相对 RC 无差异；应用版本仍为 `0.3.0-rc.1`。本次验证的是该源码及新增观察程序，不等同于重新核验已发布 ZIP 的字节。

| 检查 | 结果 |
| --- | --- |
| 锁定依赖还原 | 通过 |
| Release 解决方案构建，警告视为错误 | 通过，0 警告、0 错误 |
| 原有 Core 回归 | 106 项通过 |
| 原有 WPF 回归 | 134 项通过 |
| 独立观察 | 8 项完成；2 项现有能力符合局部目标，6 项目标未满足 |
| 模拟游戏目录的路径及内容保护 | 8 项观察均未改变该目录 |
| 运行时改动、打包及发布 | 无；`runtimeChangedFromRc=false` |

八项实际观察结果：

| ID | 观察结果 | 对后续工作的影响 |
| --- | --- | --- |
| NAV-CASTLE | 预选蓝图后打开 Alpha，最终为总览 | 修复统一打开请求的栏目传递 |
| NAV-BEHAVIOR | 预选行为后打开 Alpha，最终为总览 | 同上，不能只修蓝图分支 |
| LEAVE-DRAFT | 当前离开流程请求 1 次决策，取消后不继续，A 原始输入保留 | 将激活与关闭拆开；原有取消保护继续保留 |
| LOCAL-FILE-DRAFT | 同作品已有蓝图/行为经列表打开后，无效输入保留 | 保护现有正确路径；不把此结果外推到模板及跨作品 |
| BUILTIN-IDENTITY | 列表为“鲍德温”，当前作品身份为 `Baldwin` | 统一身份解析；默认资料和头像仍需真实安装验证 |
| CREATE-PREVIEWS | 创建内容控件树中图片和蓝图画布均为 0 | 与用户截图共同保留缺少预览的证据；不代替视觉验收 |
| SIEGE-CONTEXT | 主攻城目录仍有 `41:射石炮`、`61:弩炮` | 按字段用途修正菜单，同时保留旧值和蓝图塔防能力 |
| CORE-SESSION-ISOLATION | 两个 Core 会话的原始草稿和文档修改独立 | 复用现有 Core；尚不能据此认定多工作区 UI 已实现 |

完整本地证据目录为 `artifacts/0.4-preparation/20261206-211446-1926e4/`（目录名使用 UTC），本次报告及日志共约 52 KiB。该目录包含两套回归日志、构建日志、观察 JSON、准备结果及受测源码清单；不包含自包含运行时副本。

| 记录 | SHA-256 |
| --- | --- |
| `preparation-result.json` | `A122993A27F1C9AA8BF9D4BBE21A6A9A3AF9459D70938ECC1FFDD1387B3D4363` |
| `workspace-observations.json` | `896DB90274771B58EE5D90DE8A2BE5DCD83E932DDD2CC7B46E2F5961212D9BC1` |
| `core.log` | `C7037A7B03755EB3FD592D931BB0EC117565FAD4405F48B6D12C7E38F09ED827` |
| `desktop.log` | `28785ED573BEB1C5343A016C10912E6C5DACA046E411CA0206BD927C5762405B` |

受测源码清单的 SHA-256 为 `4B18A62ED94E45DC650CC29A3B207E3850F08A83F8A2087C5A47B8895E4107F4`，计算内容为脚本记录的 UTF-8 清单正文，不含保存清单文件时额外写入的结尾换行。准备文档不参与该源码指纹，因此执行后补写本节不改变受测程序来源。

## 本轮确定的开发决策

1. 继续使用 WPF 和现有 Core；先在桌面项目内建立有明确依赖的应用层目录，暂不增加框架、插件体系或拆分多个新项目。
2. 应用管理器拥有多个编辑会话。会话包装现有 `LordWorkspaceSession` / `WorkspaceWorkflow`，稳定 ID 与保存目标分开；文档历史、原始草稿、视图状态和忙碌状态有明确归属，见 [架构文档](architecture-0.4-refactor.md)。
3. 工作区采用“领主库 + 已打开作品标签 + 当前作品栏目和文件列表”。先复用可见编辑器，不为每份作品常驻一套画布。分栏比较不阻塞首个版本。
4. 首次打开请求记录目标栏目；已有作品标签恢复自己的栏目。显式打开某个文件时，文件种类决定栏目；缺少内容留在请求栏目说明状态。
5. 只读模板预览与编辑副本分开。首轮只读查看采用可明确关闭的查看上下文；临时预览标签自动替换等优化后置，避免再次造成内容被替换的歧义。
6. 保存所有按作品逐个执行现有事务；单份失败保留其草稿并汇总，继续处理其他可保存作品。用户取消则停止未开始的操作，已保存作品不回滚。退出未能完成所选保存时保留应用及未解决作品。
7. 首批保留单个独立蓝图窗口的容量，但必须固定归属作品/文件。请求另开时清楚展示已有窗口及归属，提供先停靠再打开的动作；多独立窗口暂不作为首批条件。
8. 游戏文件及单作品恢复格式优先不变；工作区列表/布局独立版本化。任何旧草稿结构变更都要验证兼容，不能仅凭版本常量未改就认定可回退。
9. 原版行为/头像/本地覆盖由统一查看上下文解析；器械选项按字段用途维护。两者分别进入批次 2、3，不在准备阶段修改 RC 行为。
10. 首个功能提交开始使用 `0.4.0-preview.1`；本次测试基础设施和文档准备继续保留 RC 版本。0.4 准备成果仅本地提交，不推送或发布。

## 首批实施任务与验收契约

| 顺序 | 任务 | 完成依据 |
| --- | --- | --- |
| 1 | 为现有编辑桥建立每作品状态容器，先由旧窗口路径适配 | 单作品原有回归继续通过；字段输入、笔刷、对比和文件选择有明确归属 |
| 2 | 加入会话管理器，区分打开、激活、关闭 | 同一目标重复打开只激活；改名不更换会话身份；激活不 Dispose 旧会话 |
| 3 | 统一打开请求与导航，迁移库双击/Enter/文件打开等入口 | 冷启动预选行为或蓝图时栏目正确；文件入口优先进入文件对应栏目 |
| 4 | 打通 A/B 多作品完整流程 | 两份未保存作品反复切换；A 无效字段、笔刷、历史和视图保留；单独保存 B 不触碰 A |
| 5 | 定向保存、保存所有、关闭及独立窗口绑定 | 操作结果带来源身份；异步操作中切换不会改目标；关闭 B 只处理 B |
| 6 | 将目标场景纳入正常通过回归，收敛旧路径 | 缺陷修复后目标必须通过；不以修改观察文字或跳过失败代替验收 |

批次 1 的新增行为回归至少覆盖：两个脏作品往返；无效原始输入；未提交绘图；各自撤销重做；当前与全部保存的部分失败和取消；大小写/规范化重复路径；改名后激活；异步 A 操作中切到 B；独立窗口操作原作品；缺少文件的栏目停留；关闭单个作品及退出取消。先覆盖模型和命令，再补 WPF 绑定，不把全部场景压在反射窗口测试上。

异常重启分别恢复、外部改动冲突、清理保留所有活动租约、资源回收、旧版副本往返和真实窗口整轮操作在批次 4 收敛；首批不得破坏现有单作品恢复能力。0.3 的独立环境、DPI 与游戏长局人工验收继续独立保留。

## 准备阶段完成检查

- [x] RC 发布、源码提交、公开下载哈希证据可追溯。
- [x] 五项反馈与七张截图已归档，问题不标为修复。
- [x] 打开、保存、恢复、全局切换和独立窗口入口完成静态定位。
- [x] 状态归属、应用层、只读查看和操作范围已有明确决策。
- [x] 八项隔离观察入口及可复跑脚本已准备。
- [x] 锁定依赖、零警告构建、原有回归和观察执行完成，并归档实际结果。
- [x] 首批任务、兼容约束及验收条件已明确。

批次 0 已完成，可以进入批次 1 的会话状态抽取与多作品流程开发。此结论不关闭已知缺陷，也不把尚未执行的真实安装、DPI 或游戏场景标记为通过。
