using System.IO;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record BlueprintAction(string Id, string Name, string Keys, bool Selection = false);
internal readonly record struct BlueprintChord(Key Key, ModifierKeys Modifiers)
{
    public override string ToString() => (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + Key;
}
internal static class BlueprintActionCatalog
{
    internal static readonly BlueprintAction[] Actions = [
        new("palette", "搜索蓝图命令", "Ctrl+Shift+P"), new("bindings", "设置蓝图快捷键", ""),
        new("copy", "复制选区", "Ctrl+C", true), new("paste", "粘贴选区", "Ctrl+V"), new("duplicate", "复制并放置所选对象", "Ctrl+D", true),
        new("delete", "删除所选对象", "Delete", true), new("array", "阵列复制", "Ctrl+Alt+D", true),
        new("group", "将所选对象编组", "Ctrl+G", true), new("groups", "管理对象组与参考线", "Ctrl+Shift+G"),
        new("snap", "切换吸附", "Ctrl+Alt+S"), new("focus", "聚焦选区", "F", true), new("focus-mode", "切换专注画布", "Tab"),
        new("play", "播放或暂停施工预览", "P"), new("order", "点选目标调整施工顺序", "Ctrl+M", true),
        new("search", "搜索绘图工具", "Ctrl+F"), new("fit", "适应完整蓝图", ""),
        new("export", "导出蓝图预览图", "Ctrl+Shift+E"),
        .. CastleCatalog.Tools.Select(tool => new BlueprintAction("tool." + tool.Id, "使用工具 · " + CastleCatalog.Name(tool.Id), ""))
    ];
    internal static string Binding(BlueprintAction action, IReadOnlyDictionary<string, string>? overrides) => overrides?.GetValueOrDefault(action.Id) ?? action.Keys;
    // Retired horizontal arrangement bindings must not invalidate an otherwise usable settings file.
    internal static Dictionary<string, string>? CurrentBindings(IReadOnlyDictionary<string, string>? overrides) =>
        overrides?.Where(pair => pair.Key is not ("arrange" or "split-stage")).ToDictionary(pair => pair.Key, pair => pair.Value);
    internal static BlueprintChord Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new InvalidDataException("请输入快捷键。");
        ModifierKeys modifiers = ModifierKeys.None;
        foreach (string part in parts[..^1]) modifiers |= part.ToLowerInvariant() switch { "ctrl" or "control" => ModifierKeys.Control, "shift" => ModifierKeys.Shift, "alt" => ModifierKeys.Alt, _ => throw new InvalidDataException("快捷键修饰键需要 Ctrl、Shift 或 Alt。") };
        if (!Enum.TryParse<Key>(parts[^1], true, out var key) || !Enum.IsDefined(key) || key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.System)
            throw new InvalidDataException("快捷键需要有效的按键。");
        return new(key, modifiers);
    }
    internal static void Validate(IReadOnlyDictionary<string, string>? overrides)
    {
        overrides = CurrentBindings(overrides);
        if (overrides is null) return;
        if (overrides.Count > Actions.Length || overrides.Any(pair => !Actions.Any(action => action.Id == pair.Key) || pair.Value is null || pair.Value.Length > 80)) throw new InvalidDataException("蓝图快捷键配置无效。");
        var occupied = new Dictionary<BlueprintChord, string>();
        foreach (var action in Actions)
        {
            string value = Binding(action, overrides); if (value.Length == 0) continue;
            var chord = Parse(value);
            if (chord.Key is Key.Escape or Key.Enter or Key.F1 or Key.F2 or Key.F11 ||
                chord.Modifiers is ModifierKeys.None or ModifierKeys.Shift && chord.Key is Key.W or Key.A or Key.S or Key.D or Key.Left or Key.Right or Key.Up or Key.Down ||
                chord.Modifiers == ModifierKeys.Control && chord.Key is Key.S or Key.O or Key.N or Key.Z or Key.Y or Key.A or Key.D0 or Key.D1 or Key.D2 or Key.D3 ||
                chord.Modifiers == ModifierKeys.Alt && chord.Key is Key.Left or Key.Right or Key.Up or Key.Down ||
                chord.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && chord.Key is Key.S or Key.D)
                throw new InvalidDataException($"{value} 用于通用操作或画布平移，请选择其他按键。");
            if (occupied.TryGetValue(chord, out string? existing)) throw new InvalidDataException($"“{action.Name}”与“{existing}”使用了相同快捷键 {chord}。");
            occupied[chord] = action.Name;
        }
    }
}
