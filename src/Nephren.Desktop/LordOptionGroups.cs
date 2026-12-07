using Nephren.Core;

namespace Nephren.Desktop;

internal static class LordOptionGroups
{
    public const string Profile = "领主档案";
    public const string Media = "语音与媒体";
    public static IReadOnlyList<string> Categories { get; } =
        ["领主属性", Media, "经济与市场", "建造与生产", "招募策略", "开局部队", "防御部队", "骚扰部队", "攻城与盟友"];

    public static string CategoryOf(LordField field) => field.Id == "opponent_type_for_speech" ? Media : field.Group;

    public static string For(LordField field) => field.Group switch
    {
        "领主属性" => field.Id switch
        {
            "lord_hps_percent" or "lord_power_display_level" => "实力与生命值",
            "use_improved_sieging" => "攻城行为",
            "opponent_type_for_speech" => "行为语音身份",
            _ => Profile
        },
        "经济与市场" => field.Id switch
        {
            "pester_for_goods_delay" or "send_goods_margin" => "盟友物资",
            "trade_minimum" or "base_gold_reserves" => "物资与金币储备",
            "sell_food_at" => "市场出售",
            var id when id.StartsWith("trade_", StringComparison.Ordinal) => "市场出售",
            var id when id.StartsWith("buy_", StringComparison.Ordinal) => "市场购买",
            _ => "民望、税收与消费"
        },
        "建造与生产" => field.Id switch
        {
            "build_rate" or "crushed_building_delay" => "施工与维修",
            "farm_types" or "people_to_farm_ratio" or "max_farms" => "农业",
            "sell_all" => "始终出售",
            var id when id.EndsWith("_make", StringComparison.Ordinal) => "武器生产",
            _ => "原料开采"
        },
        "招募策略" => field.Id == "troop_production_rate" ? "招募间隔" : "各势态的招募权重",
        "开局部队" => field.Label,
        "防御部队" => field.Id switch
        {
            "defensive_troops" or "defensive_trigger_level" or "defense_patrol_trigger_level" => "防御招募与分配",
            "dog_points_count" or "dog_release_timing" or "buy_defense_machines_at" or "buy_defense_machines_delay" => "器械与战犬",
            "economy_protection_type" or "economy_protection_number" or "bodyguard_type" or "bodyguard_number" => "经济区与护卫",
            "moat_digger_type" or "moat_diggers" => "挖掘分队",
            _ => "巡逻"
        },
        "骚扰部队" => field.Id switch
        {
            "max_harrasment_machines" or "harrasment_machines" => "骚扰器械",
            "harrass_delay" => "目标重选",
            _ => "兵力与兵种"
        },
        "攻城与盟友" => field.Id switch
        {
            "siege_trigger_level" or "siege_trigger_variance" or "siege_max_troops" or
                "siege_normal_wave_multiplier" or "siege_high_gold_wave_multiplier" => "出兵门槛与波次",
            "siege_troops_on_site_percent" or "siege_troops_at_home_percent" or
                "siege_soften_up_delay" or "siege_victory_delay" => "集结、进攻与撤退",
            "siege_cow_timer" or "siege_machines" or "siege_eng_amount" or "siege_moat_troop" or "siege_moat_amount" or
                "siege_assasin_amount" or "siege_ladder_amount" or "siege_tunnel_amount" => "器械与专业兵",
            "who_to_pick_on" or "percent_chance_waiting_for_joint_attack" or "siege_troops_before_will_come_to_rescue" => "目标与盟友协作",
            _ => "部队编制"
        },
        _ => field.Group
    };
}
