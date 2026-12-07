using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class LordEditor
{
    private sealed record Choice(int? Value, string Label, bool IsRaw = false);

    private SlotInput CreateInput(LordField field, int? index, string label)
    {
        int? original = Value(document!, field, index);
        string controlName = index is null ? label : $"{field.Label} · {label}";
        SlotInput input;
        if (field.Options is { } options)
        {
            var choices = LordSchema.Options[options].Select(option => new Choice(option.Value, option.Label)).ToList();
            if (original is int id && choices.All(choice => choice.Value != id))
                choices.Insert(0, new Choice(id, LordSchema.LegacyOptionLabel(field, id) ?? $"原始值 {id}"));
            if (field.Optional || original is null)
                choices.Insert(0, new Choice(null, field.Optional ? "未指定" : "未设置"));

            var selected = choices.First(choice => choice.Value == original);
            var rawChoice = new Choice(null, "输入原始编号…", true);
            choices.Add(rawChoice);
            var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Choice.Label), SelectedItem = selected,
                MaxDropDownHeight = 320, MinHeight = 29, Padding = new Thickness(6, 3, 6, 3) };
            var raw = NumberBox(original?.ToString(CultureInfo.CurrentCulture) ?? "");
            raw.Visibility = Visibility.Collapsed;
            raw.Margin = new Thickness(0, 4, 0, 0);
            var panel = new StackPanel();
            panel.Children.Add(combo);
            panel.Children.Add(raw);
            combo.SelectionChanged += (_, _) =>
            {
                bool editing = combo.SelectedItem is Choice { IsRaw: true };
                raw.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
                if (editing)
                    raw.Focus();
                else if (combo.SelectedItem is Choice choice)
                    raw.Text = choice.Value?.ToString(CultureInfo.CurrentCulture) ?? "";
            };
            AutomationProperties.SetName(raw, $"{controlName} 原始编号");
            SetFieldHelp(raw, field, index);
            input = new SlotInput(field, index, original, combo, panel, raw);
        }
        else
        {
            var box = NumberBox(original is int number ? FormatNumber(field, number) : "");
            var editor = field.Slider is { } range ? CreateSlider(field, index, controlName, box, range, original) : CreateNumberRow(field, box);
            input = new SlotInput(field, index, original, box, editor);
        }
        SetFieldHelp(input.Control, field, index);
        AutomationProperties.SetName(input.Control, controlName);
        inputs.Add(input);
        WirePendingInput(input);
        return input;
    }

    private static TextBox NumberBox(string text) => new() { Text = text, MinHeight = 29, Padding = new Thickness(7, 5, 7, 4) };

    private FrameworkElement CreateNumberRow(LordField field, TextBox box, Slider? slider = null)
    {
        if (field.Unit is null && slider is null)
            return box;

        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        if (field.Unit is { } unit)
        {
            var label = new TextBlock { Text = unit, Style = (Style)FindResource("MutedLabel"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
            DockPanel.SetDock(label, Dock.Right);
            row.Children.Add(label);
        }
        if (slider is not null)
        {
            box.Width = 60;
            box.Margin = new Thickness(7, 0, 0, 0);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            row.Children.Add(slider);
        }
        else
            row.Children.Add(box);
        return row;
    }

    private FrameworkElement CreateSlider(LordField field, int? index, string label, TextBox box, LordSlider range, int? original)
    {
        var slider = new Slider
        {
            Minimum = range.Minimum, Maximum = range.Maximum, VerticalAlignment = VerticalAlignment.Center,
            IsSnapToTickEnabled = true, TickFrequency = (double)range.Step, SmallChange = 1,
            LargeChange = Math.Max(1, (range.Maximum - range.Minimum) / 10), IsMoveToPointEnabled = true,
            Value = original is int number ? (double)number / field.Scale : range.Minimum
        };
        AutomationProperties.SetName(slider, $"{label} 滑杆");
        SetFieldHelp(slider, field, index);
        bool sync = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!sync)
                box.Text = FormatNumber(field, (int)Math.Round(e.NewValue * field.Scale));
        };
        slider.PreviewMouseWheel += (_, e) =>
        {
            if (!slider.IsKeyboardFocusWithin || e.Delta == 0)
                return;
            slider.Value += Math.Sign(e.Delta) * slider.SmallChange;
            e.Handled = true;
        };
        box.TextChanged += (_, _) =>
        {
            if (!TryReadNumber(field, box.Text.Trim(), out int value))
                return;
            sync = true;
            slider.Value = (double)value / field.Scale;
            sync = false;
        };
        return CreateNumberRow(field, box, slider);
    }

    private void SetFieldHelp(FrameworkElement target, LordField field, int? index = null)
    {
        string title = field.Label;
        if (index is int slot)
            title += $" · {LordSchema.SlotLabel(field, slot)}";
        var help = new StackPanel { MaxWidth = 365 };
        help.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(field.Description))
            help.Children.Add(new TextBlock { Text = field.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        target.ToolTip = help;
        ToolTipService.SetShowDuration(target, 20000);
        ToolTipService.SetInitialShowDelay(target, 350);
        AutomationProperties.SetHelpText(target, field.Description);
    }

    private static int? ReadInput(SlotInput input)
    {
        if (input.Control is ComboBox { SelectedItem: Choice { IsRaw: false } choice })
            return choice.Value;
        var box = input.RawInput ?? (TextBox)input.Control;
        string text = box.Text.Trim();
        if (text.Length == 0 && input.RawInput is null && input.Original is null)
            return null;
        if (TryReadNumber(input.Field, text, out int value))
            return value;

        string label = input.Index is int slot ? $"{input.Field.Label} · {LordSchema.SlotLabel(input.Field, slot)}" : input.Field.Label;
        throw new FormatException(input.Field.Scale == 100 ? $"{label}需要一个最多两位小数的百分数。" : $"{label}需要一个 32 位整数。");
    }

    private static bool TryReadNumber(LordField field, string text, out int value)
    {
        if (field.Scale == 1)
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);
        value = 0;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out decimal number) ||
            number < (decimal)int.MinValue / field.Scale || number > (decimal)int.MaxValue / field.Scale)
            return false;
        decimal scaled = number * field.Scale;
        if (decimal.Truncate(scaled) != scaled)
            return false;
        value = (int)scaled;
        return true;
    }

    private static string FormatNumber(LordField field, int value) => ((decimal)value / field.Scale).ToString("0.##", CultureInfo.CurrentCulture);

    private static string WithUnit(LordField field, string value) => field.Unit switch { "%" => value + "%", null => value, _ => $"{value} {field.Unit}" };

    private static string FormatValue(LordField field, int? value)
    {
        if (value is not int number)
            return field.Optional ? "未指定" : "—";
        if (LordSchema.LegacyOptionLabel(field, number) is { } legacy) return legacy;
        if (field.Options is { } options && LordSchema.Options[options].FirstOrDefault(option => option.Value == number) is { } named)
            return named.Label;
        return WithUnit(field, FormatNumber(field, number));
    }
}
