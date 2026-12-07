using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class LordEditor
{
    private sealed record FieldDraft(string Id, int? Index, string Text);
    private sealed record MediaDraft(string Tag, string Text, string? Original = null);
    private sealed record EditorDraft(FieldDraft[] Fields, MediaDraft[] Media);
    private readonly Dictionary<string, FieldDraft> inputDraft = [];
    public event EventHandler? PendingChanged;
    internal event EventHandler? ComparisonChanged;
    internal (LordDocument? Document, string Label) Comparison => (comparison, comparisonLabel);
    internal bool IsMediaBusy => MediaPane.IsBusy;
    internal bool HasPendingEdits => CaptureDraft().Length != 0;
    internal void StopMediaPreview() => MediaPane.StopPreview();
    internal void ResetProfile() => SetLordProfile(null);
    internal void OpenProfile()
    {
        ClearFilters();
        RefreshFields("领主属性");
    }

    private void MediaTextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => PendingChanged?.Invoke(this, EventArgs.Empty);
    private static string DraftKey(string id, int? index) => index is int slot ? $"{id}[{slot}]" : id;

    private void RememberInputs()
    {
        if (document is null) return;
        foreach (var input in inputs)
        {
            string key = DraftKey(input.Field.Id, input.Index);
            string text;
            int? value = null;
            bool valid = true;
            try { value = ReadInput(input); }
            catch (FormatException) { valid = false; }
            int? original = input.Index is int slot ? document.Value(input.Field.Id, slot) : document.Value(input.Field.Id);
            if (valid && value == original) { inputDraft.Remove(key); continue; }
            if (input.Control is ComboBox { SelectedItem: Choice { IsRaw: false } choice })
                text = choice.Value?.ToString(CultureInfo.CurrentCulture) ?? "";
            else text = (input.RawInput ?? (TextBox)input.Control).Text;
            inputDraft[key] = new(input.Field.Id, input.Index, text);
        }
        if (flags.Count > 0)
        {
            int original = document.Value("use_improved_sieging") ?? 0;
            int bits = original;
            foreach (var flag in flags) bits = flag.Control.IsChecked == true ? bits | flag.Mask : bits & ~flag.Mask;
            if (bits == original) inputDraft.Remove("use_improved_sieging");
            else inputDraft["use_improved_sieging"] = new("use_improved_sieging", null, bits.ToString(CultureInfo.CurrentCulture));
        }
    }

    internal string CaptureDraft()
    {
        RememberInputs();
        var media = PendingMediaEdits().Select(edit => new MediaDraft(edit.Tag, edit.Text, edit.OriginalText)).ToArray();
        return inputDraft.Count == 0 && media.Length == 0 ? "" : JsonSerializer.Serialize(new EditorDraft(inputDraft.Values.ToArray(), media));
    }

    internal static bool CanReadRecoveryDraft(string source)
    {
        var draft = JsonSerializer.Deserialize<EditorDraft>(source);
        return draft is { Fields: not null, Media: not null } && draft.Fields.All(field=>field is not null && field.Id is not null && field.Text is not null &&
            LordSchema.Fields.Any(schema=>schema.Id == field.Id && (schema.Length == 0 ? field.Index is null : field.Index is >= 0 && field.Index < schema.Length))) &&
            draft.Media.All(value=>value is not null && value.Tag is not null && value.Text is not null);
    }

    internal void RestoreDraft(string? source)
    {
        if (string.IsNullOrEmpty(source)) return;
        var draft = JsonSerializer.Deserialize<EditorDraft>(source);
        if (draft is null) return;
        inputDraft.Clear();
        foreach (var field in draft.Fields) inputDraft[DraftKey(field.Id, field.Index)] = field;
        var slots = (titles?.Slots ?? []).Concat(MediaPane.TextSlots).ToDictionary(slot => slot.Tag);
        foreach (var value in draft.Media)
            if (slots.TryGetValue(value.Tag, out var slot)) slot.Text = value.Text;
        RefreshFields(rememberInputs: false);
    }

    internal static void ApplyDraftToDocument(LordDocument target, string source)
    {
        var draft = JsonSerializer.Deserialize<EditorDraft>(source);
        if (draft is not null) target.SetEdits(ParseDraftEdits(draft.Fields));
    }

    internal static string WithoutSubtitleDrafts(string pending)
    {
        if(pending.Length==0) return pending;
        var root=System.Text.Json.Nodes.JsonNode.Parse(pending)!.AsObject();
        if(root["Editors"] is not System.Text.Json.Nodes.JsonObject editors) throw new InvalidDataException("作品草稿无法识别，尚未应用。");
        foreach(string key in editors.Select(pair=>pair.Key).ToArray())
        {
            if(!key.StartsWith("lord:",StringComparison.Ordinal) || editors[key]?.GetValue<string>() is not { Length:>0 } raw) continue;
            var draft=System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsObject();
            if(draft["Media"] is not System.Text.Json.Nodes.JsonArray media) throw new InvalidDataException("媒体草稿无法识别，尚未应用。");
            for(int i=media.Count-1;i>=0;i--)
                if(media[i]?["Tag"]?.GetValue<string>() is { } tag && CustomLordMedia.Subtitles.Contains(tag,StringComparer.Ordinal)) media.RemoveAt(i);
            if(draft["Fields"] is System.Text.Json.Nodes.JsonArray { Count:0 } && media.Count==0) editors.Remove(key);
            else editors[key]=draft.ToJsonString();
        }
        return root.ToJsonString();
    }

    internal static void ApplyDraftMedia(LordWorkspaceSession workspace, IEnumerable<string> sources)
    {
        if (!workspace.IsCustom) return;
        var values = new Dictionary<string, MediaDraft>();
        foreach (string source in sources)
        {
            using var json = JsonDocument.Parse(source);
            if (!json.RootElement.TryGetProperty("Media", out _)) continue;
            if (JsonSerializer.Deserialize<EditorDraft>(source) is { } draft)
                foreach (var media in draft.Media)
                {
                    if (!CustomLordMedia.Nicknames.Contains(media.Tag) && !CustomLordMedia.Subtitles.Contains(media.Tag))
                        throw new FormatException("无法识别媒体草稿条目：" + media.Tag + "。原始草稿仍保留。");
                    values[media.Tag] = media;
                }
        }
        if (values.Count == 0) return;
        string original = workspace.WorkingDeployment.ReadMediaText(workspace.Name), text = original;
        foreach (var value in values.Values)
        {
            string current = CustomLordMedia.GetText(text, value.Tag);
            if (value.Original is { } baseline && current != baseline && current != value.Text.Trim())
                throw new System.IO.IOException(workspace.Name + " / " + value.Tag + "：称号或字幕已在外部更改，原始输入仍保留。");
            text = new LordMediaText(value.Tag, value.Tag, text) { Text = value.Text }.ApplyTo(text);
        }
        if (text != original) workspace.WorkingDeployment.SaveMediaText(workspace.Name, text, original);
        workspace.CaptureFiles(["media/text.txt"]);
    }

    private static IEnumerable<(LordField Field, int? Index, int? Value)> ParseDraftEdits(IEnumerable<FieldDraft> values)
    {
        foreach (var draft in values)
        {
            var field = LordSchema.Fields.FirstOrDefault(field => field.Id == draft.Id) ?? throw new FormatException("无法识别暂存字段。");
            if (draft.Text.Length == 0 && field.Optional && draft.Index is null) { yield return (field, null, null); continue; }
            if (!TryReadNumber(field, draft.Text.Trim(), out int value)) throw new FormatException($"{field.Label}的输入无效，请修正后保存全部。");
            yield return (field, draft.Index, value);
        }
    }

    private void WirePendingInput(SlotInput input)
    {
        if (inputDraft.TryGetValue(DraftKey(input.Field.Id, input.Index), out var draft))
        {
            if (input.Control is ComboBox combo)
            {
                bool numeric = int.TryParse(draft.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int value);
                var choice = combo.Items.OfType<Choice>().FirstOrDefault(choice => !choice.IsRaw && choice.Value == (numeric ? value : (int?)null));
                combo.SelectedItem = choice ?? combo.Items.OfType<Choice>().First(choice => choice.IsRaw);
                if (input.RawInput is not null) input.RawInput.Text = draft.Text;
            }
            else ((TextBox)input.Control).Text = draft.Text;
        }
        if (input.Control is ComboBox select) select.SelectionChanged += (_, _) => NotifyPending();
        else if (input.Control is TextBox box) box.TextChanged += (_, _) => NotifyPending();
        if (input.RawInput is { } raw) raw.TextChanged += (_, _) => NotifyPending();
    }

    private void NotifyPending()
    {
        if (!refreshing) PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshProfileOnly(string? category)
    {
        bool previous = refreshing;
        refreshing = true;
        try
        {
            EmptyPane.Visibility = Visibility.Collapsed;
            EditorPane.Visibility = Visibility.Visible;
            DocumentName.Text = profile?.Name ?? "领主属性";
            DocumentName.ToolTip = "媒体属于当前领主；选择行为文件后可编辑策略";
            var categories = new[] { new CategoryItem("领主属性", 0, 0), new CategoryItem(LordOptionGroups.Media, 0, MediaPane.EventCount) };
            currentCategory = category == LordOptionGroups.Media ? category : "领主属性";
            CategoryList.ItemsSource = categories;
            CategoryList.SelectedItem = categories.First(item => item.Name == currentCategory);
            CategoryTitle.Text = currentCategory;
            inputs.Clear();
            flags.Clear();
            InputsPanel.Children.Clear();
            NoField.Visibility = Visibility.Collapsed;
            MediaPane.Visibility = currentCategory == LordOptionGroups.Media ? Visibility.Visible : Visibility.Collapsed;
            if (currentCategory != LordOptionGroups.Media)
            {
                profileCard = new ContentControl { ContentTemplate = (DataTemplate)FindResource("LordProfileCard"),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new ProfileCard(profile, titles, new StackPanel()) };
                InputsPanel.Children.Add(profileCard);
            }
        }
        finally { refreshing = previous; }
    }
}
