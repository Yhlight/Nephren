# Nephren 领主配置字段对照

基线为游戏 V2.8.2（Steam Build 24816905）与编辑器 V1.11（Steam Build 24595650）。对照表沿用 `.lordjson` 的字段拼写，解释依据当前 XAML、属性写入代码、游戏转换入口和模板值。涉及具体对局表现的条目沿用控件提示的含义，实战结果仍需在游戏中验证。

所有字段位于根对象的 `lord` 下，均为整数或定长整数数组。数组下标从零开始，表中的长度是文件结构。详细分支及静态/隔离验证范围见 [字段行为研究](lord-behavior-research.md)。当前游戏读取 118 个字段，原版编辑器模型声明 117 个，界面的 264 个可编辑控件对应其中 114 个不同字段。攻城的两个复选框共用一个字段。下列属性可在 `PnlEditLord.xaml` 及 `PnlEditLordViewModel` 中按名称定位。数字编号的属性范围包含两端，依次对应从零开始的槽。

## 领主通用属性

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 旗帜大小 | `flag_type` | `SelectedFlag` | `-1` 无，`10` 小，`11` 中，`12` 大，`13` 巨，`15` 骷髅旗。 |
| 改进攻城、更激进攻城 | `use_improved_sieging` | `UseAdvancedAI`、`UseAdvancedAI2` | 位掩码。`0x1` 对应改进对城墙、塔和门楼的处理，`0x2` 对应更积极出兵和就近攻击建筑。两位独立保存。 |
| 领主外观派系 | `lord_gfx_type` | `SelectedLordFaction` | 十字军 `0/4`、阿拉伯 `1/6`、贝都因 `2/7`，每对依次为男、女。 |
| 领主实力 | `lord_power_display_level` | `SelectedLordPowerDisplayLevel` | 界面显示档位 `0–10`。 |
| 领主生命值 | `lord_hps_percent` | `HPPercentage` | 原版界面 `50–200`%，存储整数百分数。 |
| 模板领主身份 | `opponent_type` | 模板来源 | UI 无直接编辑项。原版默认模板 ID `1–29`，与界面目录用的零基索引相差一。 |
| 语音领主身份 | `opponent_type_for_speech` | 游戏侧字段 | 本体读取的字段。内置默认与模板 ID 一致。原生引擎应用扩展配置时会按对局中的原有身份重写运行时语音字段。导入文件时可保留已有值。 |

Nephren 的两个身份下拉使用游戏内置领主的姓名和 ID。语音身份可以选「未指定」，保存时省略该字段；这个参数只保留行为身份，不会提供录音。模板身份选择只编辑此字段。领主生命值按原版的 `50–200%` 提供滑杆，同时允许输入原始百分值。民望滑杆支持 `0.01%`，保留文件中以百分数的百分之一存储的精度。

自定义领主复用原版媒体：连接自己的游戏安装，在「语音与媒体 → 复用原版领主」选择来源，确认后点「应用原版领主」。整体替换 32 个语音槽位、30 条字幕和 4 个表情槽位；原版缺失项清空，不沿用另一领主素材。原始字幕输入也被替换；称号、未知文字条目及行为参数保留。可一次撤销恢复应用前的媒体及相关未保存字幕，保留后来修改的其他字段；保存作品后才写入 CustomMedia。选择来源不修改行为身份，也不修改游戏原版文件。录音当前读取英语 AI WAV，字幕读取游戏当前文本语言。经典前四位各可对应 15 条录音，当前安装没有其可复用的 WebM 表情；界面显示实际数量。其他原版表情按四个自定义槽位映射，事件搭配遵循自定义领主规则。「一键清空语音」只移除录音，保留字幕、表情和称号；同样可撤销并在保存后生效。

## 经济与市场

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 危急民望阈值 | `vlow_popularity` | `CriticalPopThreshold` | 界面百分数 ×100，例如 `40` 存为 `4000`。 |
| 低民望阈值 | `low_popularity` | `LowPopThreshold` | 同一量纲。原版操作中会联动上下相邻阈值。 |
| 高民望阈值 | `high_popularity` | `HighPopThreshold` | 同一量纲。原版提示该阈值会影响提高税率。 |
| 最低税率 | `min_tax` | `MinTax` | 使用税率枚举 `0–12`。 |
| 最高税率 | `max_tax` | `MaxTax` | 使用同一枚举。 |
| 双倍口粮阈值 | `ration_boost` | `DoubleRationThreshold` | 决定是否考虑加倍口粮的最低粮食库存。 |
| 麦酒使用 | `use_of_ale` | `SelectedAleAllowance`（隐藏） | 当前 UI 隐藏，代码枚举 `0` 无、`1` 低、`2` 高。本体传输该值。 |
| 宗教使用 | `use_of_religion` | `SelectedReligionAllowance`（隐藏） | 当前 UI 隐藏，代码枚举 `0` 无、`1` 低、`2` 高。本体传输该值。 |
| 单次食物购买量 | `buy_food_amount` | `FoodPurchaseAmount` | 库存单位数。 |
| 单次武器购买量 | `buy_weapons` | `WeaponPurchaseAmount` | 武器单位数。 |
| 向盟友请求物资间隔 | `pester_for_goods_delay` | `PesterGoodsDelay` | 提示单位为 tick。 |
| 向盟友发送物资的保留量 | `send_goods_margin` | `GoodsSendMargin` | 发送后需保有的库存。 |
| 食物出售阈值 | `sell_food_at` | `SellFoodMargin` | 库存阈值。 |
| 苹果购买阈值 | `buy_apples_at` | `AppleBuyMargin` | `-1` 跳过此项自动购买；库存低于正阈值时安排购买。 |
| 奶酪购买阈值 | `buy_cheese_at` | `CheeseBuyMargin` | `-1` 跳过此项自动购买；库存低于正阈值时安排购买。 |
| 面包购买阈值 | `buy_bread_at` | `BreadBuyMargin` | `-1` 跳过此项自动购买；库存低于正阈值时安排购买。 |
| 小麦购买阈值 | `buy_wheat_at` | `WheatBuyMargin` | `-1` 跳过此项自动购买；库存低于正阈值时安排购买。 |
| 啤酒花购买阈值 | `buy_hops_at` | `HopBuyMargin` | `-1` 跳过此项自动购买；库存低于正阈值时安排购买。 |
| 木材出售阈值 | `trade_wood_at` | `WoodSellMargin` | 库存阈值。 |
| 石料出售阈值 | `trade_stone_at` | `StoneSellMargin` | 库存阈值。 |
| 通用物资出售阈值 | `trade_resources_at` | `MiscSellMargin` | 其他物资使用的通用阈值。 |
| 武器出售阈值 | `trade_weapons_at` | `WeaponSellMargin` | 库存阈值。 |
| 麦酒出售阈值 | `trade_ale_at` | `AleSellMargin` | 库存阈值。 |
| 沥青出售阈值 | `trade_pitch_at` | `PitchSellMargin` | 库存阈值。 |
| 面粉出售阈值 | `trade_flour_at` | `FlourSellMargin` | 库存阈值。 |
| 交易最低保留量 | `trade_minimum` | `SaleVariance` | 原版提示把该值与各物资的阈值合用。 |
| 基础金币储备 | `base_gold_reserves` | `BaseGoldReserve` | 购买物资时的金币保留量。 |

税率 `0–12` 依次为慷慨贿赂、大额贿赂、小额贿赂、无、低、普通、高、吝啬、敲诈式、非常残酷、更加残酷、极其残酷、作弊。对民望阈值保留原始精度，编辑器可提示阈值顺序问题。原版 `SetStartingValues` 将民望除以 100 后通过属性写回，因此可能丢失低两位。

## 建造与生产

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 建造间隔 | `build_rate` | `BuildDelay` | 蓝图项目之间的等待，提示单位为 tick。 |
| 建筑修复延迟 | `crushed_building_delay` | `BuildingRepairDelay` | 受损后的修复等待。 |
| 每农场人口阈值 | `people_to_farm_ratio` | `PopulationPerFarm` | 已有小麦、苹果或奶牛农场时，比较当前人口与该组农场数量的整数比值。 |
| 每伐木场人口阈值 | `extract_wood_ratio` | `PopulationPerWoodCutter` | 人口相关建造阈值。 |
| 每采石场人口阈值 | `extract_stone_ratio` | `PopulationPerQuarry` | `0` 停建。第一座可在达到该值或人口达 16 时尝试。 |
| 每铁矿人口阈值 | `extract_iron_ratio` | `PopulationPerIronMine` | `0` 停建。第一座按当前人口判断。 |
| 每沥青坑人口阈值 | `extract_pitch_ratio` | `PopulationPerPitchDugout` | `0` 停建。第一座按当前人口判断。 |
| 农场上限 | `max_farms` | `MaximumFarmAmount` | 扩建检查统计小麦、苹果和奶牛农场。啤酒花另计。 |
| 伐木场上限 | `max_woodcutters` | `MaximumWoodCutterAmount` | 数量。 |
| 采石场上限 | `max_quarries` | `MaximumQuarryAmount` | 已有采石场后才检查上限。牛桩另行安排。 |
| 铁矿上限 | `max_mines` | `MaximumIronMineAmount` | 已有铁矿后才检查上限。 |
| 沥青坑上限 | `max_pitch_dugouts` | `MaximumPitchDugoutAmount` | 已有沥青坑后才检查上限。 |
| 农场类型与顺序 | `farm_types` | `SelectedFarm1`–`SelectedFarm8` | 8 槽。`0` 空，`30` 小麦，`31` 啤酒花，`32` 苹果，`33` 奶牛。可重复，走到空槽或列表末尾会回到首槽。 |
| 铁匠铺生产 | `blacksmiths_make` | `SelectedBlackSmithMode` | `21` 链锤，`22` 剑，`-999` 两者。 |
| 制弓匠生产 | `fletchers_make` | `SelectedFletcherMode` | `17` 弓，`18` 弩，`-999` 两者。 |
| 长矛工坊生产 | `poleturners_make` | `SelectedPoleturnerMode` | `19` 长矛，`20` 长枪，`-999` 两者。 |
| 始终出售的物资 | `sell_all` | `BannedResource1`–`BannedResource15` | 15 槽，每槽存资源 ID，`0` 空。内置模板普遍有中间空槽，因此按原位置保存。 |

`sell_all` 的下拉选项对应 `GameResources`，本体使用 `Enums.Goods`。这些选项为 `0` 无、`2` 木材、`3` 啤酒花、`4` 石料、`5` 牛皮、`6` 铁、`7` 沥青、`9` 小麦、`10` 面包、`11` 奶酪、`12` 肉、`13` 苹果、`14` 麦酒、`16` 面粉、`17` 弓、`18` 弩、`19` 长矛、`20` 长枪、`21` 链锤、`22` 剑、`23` 皮甲、`24` 金属甲。当前汉化把 `5` 和 `23` 都显示为皮甲，游戏枚举分别是 `STORED_COW_HIDES` 和 `STORED_LEATHER_ARMOUR`。资源上限、允许购买、常卖、工坊生产和城堡布局可以跨面板交叉检查。手册中以铁矿为例，AIC 决定铁矿建造条件，AIV 可提供工业建筑链所需的城镇和工坊占地。

### 依赖地图的产业

采石场、牛桩、铁矿、沥青坑和四种农场由 AI 按地图寻找位置。AIV 安排仓库、粮仓、市场及加工建筑，也可以用 `99` 绘制消耗沥青的防御地块。开采所需的石料点、铁矿点、沼泽和农地来自对局地图。采石还需要牛桩的牛把石料运进仓库。 [Firefly 官方编辑器指南](https://steamcommunity.com/sharedfiles/filedetails/?id=3669320761)

V2.8.2 游戏本体的自动建设分支使用以下条件，另有建造成本和地图选址检查。

- 采石、采铁、采沥青要求对应人口阈值大于 0。当该产业已有建筑时，现有数量须小于上限，且 `当前人口 ÷ 现有数量` 的整数结果须达到人口阈值。首座铁矿和沥青坑直接比较当前人口与阈值。首座采石场使用配置值与 16 之中的较小值。三项上限填 `0` 时仍可能通过首座检查。
- 农场扩建使用相同的整数比值判断，分母为已计入的小麦、苹果和奶牛农场数。该计数为零时直接通过人口和上限检查，再判断当前槽位与可用地块。把全部类型槽设为「无」可以停止安排农场。
- AI 成功安排一座农场后推进类型槽。遇到 `0` 会回到首槽，因此应连续填写所需类型。仅设置一项也可循环建设。选择后续类型时，若啤酒花数量达到 `max(3, 向上取整(农场上限 ÷ 4))`，轮换会尝试跳到其他类型。这个门槛用于选择槽位，单一啤酒花配置仍可能继续选择啤酒花。

上述判断为静态核验。可在同版本的 `CrusaderDE.dll` 对照自动建设入口 RVA `0x539F7`、农场判断 `0x2DBA0`、铁矿 `0x2DC80`、沥青坑 `0x2DF10`、采石 `0x2E0D0` 和农场轮换 `0x2CCC0`。

## 军事指挥与招募

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 防御兵招募权重 | `chance_of_defensive` | `WeakDefenseModeProb`、`NormalDefenseModeProb`、`StrongDefenseModeProb` | 3 槽，对应普通、弱、强。 |
| 骚扰兵招募权重 | `chance_of_harrasment` | `WeakHarassModeProb`、`NormalHarassModeProb`、`StrongHarassModeProb` | 3 槽，对应普通、弱、强。 |
| 攻城兵招募权重 | `chance_of_seiging` | `WeakSiegeModeProb`、`NormalSiegeModeProb`、`StrongSiegeModeProb` | 3 槽，对应普通、弱、强。 |
| 尝试招募间隔 | `troop_production_rate` | `WeakRecruitIntervalProb`、`NormalRecruitIntervalProb`、`StrongRecruitIntervalProb` | 3 槽，对应普通、弱、强。值 `0` 每天两次、`1` 每天一次、`4` 每周一次、`8` 每两周一次。 |

界面列顺序为弱、普通、强，写回索引依次为 `1, 0, 2`。原生招募例程先取当前势态的三个值，以总和作为抽选范围。例如防御、骚扰、攻城填 `75／15／5` 时，初始占比按 `75／95`、`15／95` 和 `5／95` 计算。三项全零时跳过抽选，由游戏内置条件决定。实际出兵还取决于兵力、库存和对局条件。

领主配置中的「显示说明」可展开选项用途和相关参数。已知取值来自原版控件、游戏字段或转换结果。购买阈值的负值与防御兵力分配已补充本体分支核查，见 [字段行为研究](lord-behavior-research.md)。麦酒和宗教仍只确认了枚举与传输，没有据此声明具体对局效果。

## 防御部队

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 防御兵种 | `defensive_troops` | `DefensiveUnitType1`–`DefensiveUnitType8` | 8 个兵种槽，存兵种 ID。 |
| 城内驻防分配阈值 | `defensive_trigger_level` | `TotalDefensiveTroopCount` | 原版标签为 `Defenders in Castle Count`，实际按防御兵总数分配新兵：低于阈值送驻军点，否则转保护巡逻；不是独立的城内人数计数。 |
| 防御兵力招募目标 | `defense_patrol_trigger_level` | `CastleWallTroopCount` | 常规防御招募的总人数目标，包含驻军与保护巡逻；达到目标停止该分支的招募。 |
| 机动巡逻间隔 | `move_mobile_defenders` | `WaypointPatrolInterval` | 更新计数达到此值后推进巡逻计数，与机动巡逻队数配合。 |
| 机动巡逻队数 | `max_mobile_groups` | `WaypointPatrolGroupCount` | 原版滑条 `0–5`。 |
| 防御器械购买金币阈值 | `buy_defense_machines_at` | `SiegeEngineGoldThreshold` | 金币。 |
| 防御器械建造间隔 | `buy_defense_machines_delay` | `SiegeEnginePurchaseInterval` | 原版提示单位为 tick。 |
| 保护巡逻风格 | `defense_patrol_style` | `SelectedMobilePatrolMode` | `0` 固定、`1` 机动。 |
| 保护巡逻间隔 | `defense_patrol_delay` | `ProtectionPatrolInterval` | 搭配保护巡逻风格。 |
| 保护巡逻队数 | `defense_patrols` | `ProtectionPatrolGroups` | 原版滑条 `0–5`。 |
| 经济区防御兵种 | `economy_protection_type` | `SelectedEconomyDefenseTroop` | 使用反应部队兵种列表。原版提示其会到遇袭工人所在位置警戒。 |
| 经济区防御出动人数 | `economy_protection_number` | `EconomyDefenseTroopCount` | 队伍出动所需人数。 |
| 护卫兵种 | `bodyguard_type` | `SelectedBodyguardTroop` | 使用反应部队兵种列表。原版提示其应对攻击建筑的敌方单位。 |
| 护卫防御人数 | `bodyguard_number` | `BodyguardTroopCount` | 单位数。 |
| 防御挖掘兵种 | `moat_digger_type` | `SelectedDiggerTroop` | 使用挖掘兵种列表。 |
| 防御挖掘人数 | `moat_diggers` | `DiggerTroopCount` | 单位数。 |
| 狗笼触发值 | `dog_points_count` | `DogCageTriggerLevel` | 依附近敌军类型累计的触发点数。 |
| 狗笼释放等待 | `dog_release_timing` | `DogCageReleaseDelayLevel` | 原版提示单位为 tick。 |

## 骚扰部队

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 基础兵力 | `harrasment_trigger_level` | `HarassTroopBaseCount` | 与浮动值合用。 |
| 兵力浮动 | `harrasment_trigger_variance` | `HarassTroopCountVariance` | 与基础值合用。 |
| 骚扰兵种 | `harrasment_troops` | `HarassUnitType1`–`HarassUnitType8` | 8 个兵种槽，存兵种 ID。 |
| 骚扰器械数量上限 | `max_harrasment_machines` | `HarassSiegeEngineCount` | 数量。 |
| 骚扰器械类型 | `harrasment_machines` | `HarassSiegeEngineType1`–`HarassSiegeEngineType8` | 8 槽，使用器械建造 ID。 |
| 重新选定目标的间隔 | `harrass_delay` | `HarassRetargetDelay` | 沿用 JSON 中的拼写。 |

## 攻城部队与盟友

| 界面含义 | JSON 字段 | 原版绑定属性 | 值与实现规则 |
| --- | --- | --- | --- |
| 最低攻城兵力 | `siege_trigger_level` | `SiegeUnitBaseCount` | 与最小兵力浮动合用。 |
| 最低兵力浮动 | `siege_trigger_variance` | `SiegeUnitCountVariance` | 与最低兵力合用。 |
| 最大攻城规模 | `siege_max_troops` | `Siege_max_troops` | 字段声明默认 `200`。 |
| 普通攻城波次增量 | `siege_normal_wave_multiplier` | `Siege_normal_wave_multiplier` | 字段声明默认 `5`。原版提示每波人数增加量为波次乘对应系数。 |
| 高金币攻城波次增量 | `siege_high_gold_wave_multiplier` | `Siege_high_gold_wave_multiplier` | 字段声明默认 `7`。原版提示超过 10,000 金币时使用。 |
| 先锋兵种 | `siege_herring_troop` | `SelectedVanguardTroop` | 普通兵种列表。 |
| 先锋人数上限 | `siege_herring_amount` | `SelectedVanguardTroopLimit` | 单位数。 |
| 后备兵种 | `siege_cover_troop` | `SelectedBackupTroop` | 普通兵种列表。 |
| 后备人数上限 | `siege_cover_amount` | `BackupTroopLimit` | 单位数。 |
| 后备队数 | `siege_cover_tribes` | `BackupTroopGroups` | 原版滑条 `0–3`。 |
| 前出巡逻兵种 | `siege_storm_troop` | `SelectedPatrolTroopType` | 普通兵种列表。 |
| 前出巡逻人数上限 | `siege_storm_amount` | `PatrolTroopTypeLimit` | 单位数。 |
| 前出巡逻队数 | `siege_storm_tribes` | `PatrolTroopTypeGroups` | 原版滑条 `0–2`。 |
| 交战牵制兵种 | `siege_shock_troop` | `SelectedEngageTroopType` | 原版提示用于牵制与分散对手。 |
| 交战牵制人数上限 | `siege_shock_amount` | `EngageTroopLimit` | 原版该行只绑定兵种与数量两个字段。 |
| 器械护卫兵种 | `siege_reserve_troop` | `SelectedSiegeProtectionType` | 普通兵种列表。 |
| 器械护卫人数上限 | `siege_reserve_amount` | `SiegeProtectionLimit` | 单位数。 |
| 器械护卫队数 | `siege_reserve_tribes` | `SiegeProtectionGroupCount` | 原版滑条 `0–2`。 |
| 攻城主力兵种 | `siege_wall_troops` | `SiegeArmyUnitType1`–`SiegeArmyUnitType24` | 24 槽。原版提示应由开头连续填入。重复兵种保留为独立槽。 |
| 攻城主力人数上限 | `siege_wall_amount` | `SiegeArmyLimit` | 主力单位数。 |
| 攻城主力队数 | `siege_wall_tribes` | `SiegeArmyGroupCount` | 原版滑条 `0–8`。 |
| 抵达攻城点比例 | `siege_troops_on_site_percent` | `SiegeAdvanceArmyThreshold` | 原版滑条 `0–100`%。 |
| 撤退后回营比例 | `siege_troops_at_home_percent` | `SiegeRetreatThreshold` | 原版滑条 `0–100`%。 |
| 攻城前轰击时间 | `siege_soften_up_delay` | `CastleBombardmentDuration` | 原版提示单位为 tick。 |
| 攻城成功后撤离等待 | `siege_victory_delay` | `SuccessRetreatDelay` | 原版提示单位为 tick。 |
| 投掷牛尸间隔 | `siege_cow_timer` | `CowThrowInterval` | 原版提示单位为 tick。 |
| 攻城器械类型 | `siege_machines` | `SiegeArmySiegeEngineType1`–`SiegeArmySiegeEngineType8` | 8 槽，使用攻城器械单位 ID；不提供塔防射石炮 41 和弩炮 61。旧编号保留并提示，不自动改写。 |
| 工程师上限 | `siege_eng_amount` | `EngineerLimit` | 单位数。 |
| 攻城挖掘兵种 | `siege_moat_troop` | `SelectedDiggerType` | 使用挖掘兵种列表。 |
| 攻城挖掘人数上限 | `siege_moat_amount` | `DiggerLimit` | 单位数。 |
| 刺客上限 | `siege_assasin_amount` | `AssassinLimit` | 沿用 JSON 中的拼写。 |
| 云梯兵上限 | `siege_ladder_amount` | `LaddermanLimit` | 单位数。 |
| 地道兵上限 | `siege_tunnel_amount` | `TunnelerLimit` | 单位数。 |
| 敌对目标偏好 | `who_to_pick_on` | `TargetingPreference` | `0` 最富、`1` 最弱、`2` 最近、`3` 任意、`4` 人类玩家。 |
| 联合进攻概率 | `percent_chance_waiting_for_joint_attack` | `CooperationProb` | 原版滑条 `1–100`%。保留文件中已有的原始值。 |
| 攻城援助的兵力门槛 | `siege_troops_before_will_come_to_rescue` | `JointSiegeTroopThreshold` | 协助盟友攻城所需兵力。 |

### 兵种和器械 ID

普通兵种列表使用 `AllTroops`，完整兵种 ID 见下文开局部队表，再加上 `0` 无、`5` 地道兵、`29` 云梯兵及下面的主攻城器械 ID。反应部队允许 `5`、`22–28`、`30`、`37`、`70–76`、`78–85`。挖掘兵种选项为 `0`、`22`、`24`、`25`、`26`、`30`、`71`、`80`、`81`、`82`、`84`、`85`。完整易混淆的器械编号如下。

| 器械 | 骚扰 `harrasment_machines` | 主攻城 `siege_machines` |
| --- | --- | --- |
| 无 | `0` | `0` |
| 投石机 | `190` | `39` |
| 巨型投石机 | `191` | `40` |
| 射石炮（塔防） | 不适用 | `41` 仅保留旧值，不作为新选项 |
| 攻城塔 | `192` | `58` |
| 攻城槌 | `193` | `59` |
| 移动盾牌 | `194` | `60` |
| 弩炮（塔防） | 不适用 | `61` 仅保留旧值，不作为新选项 |
| 火弩车 | `358` | `77` |

自 0.4.0-preview.4 起，主攻城常规选项为 `0、39、40、58、59、60、77`。已有 41/61 显示为“塔防旧值”并产生警告，打开和保存不改号；手动输入原始编号仍保留兼容入口，也会收到同样警告。此处是领主配置的器械单位 ID，不与蓝图建筑/标记编号混用；蓝图中的合法塔防工具继续保留。

## 开局部队

| 游戏模式 | JSON 字段 | 属性前缀 | 长度 |
| --- | --- | --- | --- |
| 普通模式 | `starting_troops_normal` | `Normal` | 28 |
| 十字军模式 | `starting_troops_crusader` | `Crusader` | 28 |
| 死斗模式 | `starting_troops_deathmatch` | `Deathmatch` | 28 |

三种模式采用同一索引表。每个槽存数量。配置、AIV 标记和运行时兵种 ID 分别独立。表中的兵种 ID 是 `AllTroops` 使用的原版值，便于关联招募选项。把模式前缀和对应下标的后缀拼接即可得到完整属性名，例如 `NormalCrossbowmanStartingAmount` 写入 `starting_troops_normal[1]`。

Nephren 的开局部队面板沿用原版界面的兵种范围，隐藏下标 `7`、`17`、`18`、`19`。编辑和还原均按原下标写入所显示的兵种，文件中保留完整的 28 个槽及隐藏槽的原值。

| 下标 | 部队 | 兵种 ID | 原版属性后缀 |
| --- | --- | --- | --- |
| `0` | 十字军弓箭手 | `22` | `ArcherStartingAmount` |
| `1` | 弩手 | `23` | `CrossbowmanStartingAmount` |
| `2` | 长矛兵 | `24` | `SpearmanStartingAmount` |
| `3` | 长枪兵 | `25` | `PikemanStartingAmount` |
| `4` | 链锤兵 | `26` | `MacemanStartingAmount` |
| `5` | 十字军剑士 | `27` | `SwordsmanStartingAmount` |
| `6` | 骑士 | `28` | `KnightStartingAmount` |
| `7` | UI 无对应控件 | 保留原值 | — |
| `8` | 工程师 | `30` | `EngineerStartingAmount` |
| `9` | 僧侣 | `37` | `MonkStartingAmount` |
| `10` | 阿拉伯弓箭手 | `70` | `ArabianArcherStartingAmount` |
| `11` | 奴隶 | `71` | `SlaveStartingAmount` |
| `12` | 投石手 | `72` | `SlingerStartingAmount` |
| `13` | 刺客 | `73` | `AssassinStartingAmount` |
| `14` | 骑射手 | `74` | `HorseArcherStartingAmount` |
| `15` | 阿拉伯剑士 | `75` | `ArabianSwordsmanStartingAmount` |
| `16` | 掷火兵 | `76` | `FireThrowerStartingAmount` |
| `17` | 火弩车，原版 UI 隐藏 | `77`，原版 `SetStartingValues` 清零 | `FireBallistaStartingAmount`（隐藏） |
| `18` | UI 无对应控件 | 保留原值 | — |
| `19` | UI 无对应控件 | 保留原值 | — |
| `20` | 骆驼枪骑兵 | `78` | `CamelLancerStartingAmount` |
| `21` | 医师 | `79` | `HealerStartingAmount` |
| `22` | 宦官 | `80` | `EunuchStartingAmount` |
| `23` | 伏击兵 | `81` | `AmbusherStartingAmount` |
| `24` | 散兵 | `82` | `SkirmisherStartingAmount` |
| `25` | 重装骆驼兵 | `83` | `HeavyCamelStartingAmount` |
| `26` | 工兵 | `84` | `SapperStartingAmount` |
| `27` | 爆破兵 | `85` | `DemolisherStartingAmount` |

## 实现与回归定位

- **原版 UI 与设置**由 `sharedassets0.assets` 中的 `PnlEditLord.xaml` 绑定到编辑器程序集的 `CrusaderCastleEditorUnity.PnlEditLordViewModel`。各属性的 setter 指向写入字段，`SetStartingValues` 负责读入，`InitCollections` 提供下拉可选值，`PnlEditLord` 处理数组输入的先后顺序。
- **原版模板与存盘**走 `MainViewModel.OnNewLordPress`、`DefaultLordClasses.getLord`、`Helpers.LoadAIVFile`、`JsonReadWrite.LoadLord` 和 `saveLordFile`。`JsonReadWrite.NewAIC` 定义编辑器可表示的字段。
- **游戏读入**走本体程序集的 `CustomisationFileManager.ProcessExtendedLordFile`、`EngineInterface.CreateAILordConfigData`、`EngineInterface.setCustomLordConfig`。长度不足的数组会使固定索引读入失败。版本 2 的 `EncodeLordConfig` 把 279 个整数值及版本号编码成 1120 字节，供内部传输和校验，和保存给玩家的 JSON 分开。
- **验证样本**应覆盖原版隐藏字段、空槽、重复兵种、未知整数枚举、字段顺序变化、32 位整数边界、非法数组长度和非整百分比民望。修改单项后比较 JSON 路径，只接受预期变化。对引擎效果尚待确认的字段，在高级参数中标明当前证据是 UI 提示、托管字段传入或游戏实测。
