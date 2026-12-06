# 蓝图人口容量

核查日期：2026-12-06。依据 Firefly Studios《Stronghold Crusader: Definitive Edition》英文官方手册 v1.02 的 3.3 Crowding 与 10.4 Building Table：石质主堡提供 10 个住房位置，每座民居增加 8 个住房位置。

[官方手册](https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/3024040/manuals/660220d63224ed63cb17885b34e9477fd926b6e3/Stronghold_Crusader_Definitive_Edition_Manual_-_English_v1.02.pdf) · [机器可读来源](population-capacity-evidence.json)

当前 AIV 目录的主堡为类型 61（已有映射 structure 41），民居为类型 54（structure 1）。统计采用主堡基础容量 10、每座民居容量 8。手册另列其他主堡形态的 8/12 人容量，本功能不将当前 AIV 规则外推至地图编辑器的所有主堡形态。

- 整图按范围内主堡和不同民居锚点计算，例如主堡与两座民居为 26 人。
- 施工进度按已经预览到的施工步骤累计；未包含主堡时不凭空增加基础容量。
- 选区和阶段只计算本范围内建筑，界面显示“范围内人口容量”，不借入范围外的主堡。
- 同一位置的重复民居只提供一次容量，原有建造次数和材料统计继续按全部建造记录计算。
- 每个范围中的主堡基础容量最多计一次；未知类型不猜测容量。

本统计表示住房容量；实时人口、移民速度、工作人数、军队、民望、建筑被摧毁和游戏全局人数限制不由静态蓝图推算。本轮没有新增实际对局人口测试。

Core 回归覆盖主堡、民居、重复位置、施工前缀、阶段、选区、空范围及未知类型；WPF 回归覆盖主窗口、独立窗口和随施工进度刷新。
