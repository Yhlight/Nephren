using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class LordEditor : UserControl
{
    private static readonly BooleanToVisibilityConverter HelpVisibility = new();
    private LordDocument? document;
    private LordDocument? comparison;
    private string comparisonLabel = "";
    private string? currentCategory;
    private LordProfile? profile;
    private LordTitles? titles;
    private ContentControl? profileCard;
    private bool refreshing;
    private readonly List<SlotInput> inputs = [];
    private readonly List<(int Mask, bool Original, CheckBox Control)> flags = [];
    private readonly Dictionary<(string Category, string Group), bool> groupExpansion = [];
    private readonly Dictionary<string, bool> arrayExpansion = [];
    private readonly Dictionary<string, FrameworkElement> fieldElements = [];
    private readonly List<Expander> groups = [];
    private readonly WorkspacePane categoriesPane;

    private sealed class CategoryItem(string name, int fieldCount, int initialMediaCount) : INotifyPropertyChanged
    {
        private int mediaCount = initialMediaCount;

        public string Name { get; } = name;
        public int Count => fieldCount + mediaCount;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetMediaCount(int count)
        {
            if (mediaCount == count)
                return;
            mediaCount = count;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }
    }

    internal sealed record LordProfile(string Name, ImageSource? Portrait, ImageSource? PortraitBackground, LordMediaSource? Media)
    {
        public bool IsCustom => Media is not null;
    }
    private sealed record ProfileCard(LordProfile? Profile, LordTitles? Titles, FrameworkElement Fields);
    private sealed record SlotInput(LordField Field, int? Index, int? Original, Control Control, FrameworkElement Editor, TextBox? RawInput = null);

    public event EventHandler? DefaultRequested;
    public event EventHandler? NewRequested;
    public event EventHandler? AvatarRequested;
    public event RoutedEventHandler? SaveRequested;
    public event RoutedEventHandler? OpenRequested;
    public event RoutedEventHandler? MediaSettingsRequested;

    public LordEditor()
    {
        InitializeComponent();
        MediaPane.PendingChanged += (_, _) => NotifyPending();
        MediaPane.ConverterSettingsRequested += (_, e) => MediaSettingsRequested?.Invoke(this, e);
        categoriesPane = new WorkspacePane(CategoriesToggle, CategoriesPane, CategoriesSplitter, "分类", CategoriesWidth, CategoriesDivider);
        SizeChanged += (_, e) => categoriesPane.UseCompactLayout(e.NewSize.Width < 600);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (InputsPanel.IsKeyboardFocusWithin || MediaPane.IsKeyboardFocusWithin) &&
                Keyboard.FocusedElement is TextBox or Slider or ComboBox { IsDropDownOpen: false })
            {
                e.Handled = true;
                TryApply();
            }
        };
    }

    internal void ConfigureVoiceConverter(string? path) => MediaPane.SetConverter(path);

    internal void SetDefaultTemplateAvailable(bool available) =>
        EmptyDefault.Visibility = EditorDefault.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    internal bool FocusSearch()
    {
        if (document is null)
            return false;
        if (currentCategory == LordOptionGroups.Media && profile?.Media is not null)
            MediaPane.FocusSearch();
        else
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        return true;
    }

    public void ShowDocument(LordDocument value, LordDocument? baseline) => ShowDocument(value, baseline, null);

    internal void ShowDocument(LordDocument? value, LordDocument? baseline, string? baselineLabel)
    {
        inputs.Clear();
        flags.Clear();
        if (document is not null)
            document.Changed -= DocumentChanged;
        document = value;
        inputDraft.Clear();
        currentCategory = null;
        EmptyPane.Visibility = value is null ? Visibility.Visible : Visibility.Collapsed;
        EditorPane.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        if (value is null)
        {
            comparison = null;
            return;
        }
        document!.Changed += DocumentChanged;
        comparison = baseline ?? LordDocument.Parse(value.ToJson());
        comparisonLabel = baselineLabel ?? (baseline is null ? "打开时的值" : "游戏默认");
        ClearFilters();
        RefreshFields();
    }

    private void DocumentChanged(object? sender, EventArgs e)
    {
        if (!refreshing)
            RefreshFields(rememberInputs: false);
    }

    private void RequestNew(object sender, RoutedEventArgs e) => NewRequested?.Invoke(this, EventArgs.Empty);
    private void RequestOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, e);
    private void RequestDefault(object sender, RoutedEventArgs e) => DefaultRequested?.Invoke(this, EventArgs.Empty);
    private void RequestAvatar(object sender, RoutedEventArgs e) => AvatarRequested?.Invoke(this, EventArgs.Empty);
    private void RequestSave(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, e);

    internal void SetSaveLocation(string label, string destination)
    {
        SaveLocation.Text = label;
        SaveLocation.ToolTip = destination;
        SaveConfigButton.ToolTip = $"{label}（Ctrl+S）";
    }

    internal void OpenMedia()
    {
        if (profile?.Media is null)
            return;
        ClearFilters();
        RefreshFields(LordOptionGroups.Media, resetScroll: true);
    }

    internal void SetLordProfile(LordProfile? value)
    {
        if (profile?.Media != value?.Media || titles?.ReadError is not null)
            titles = value?.Media is { } media ? new LordTitles(media) : null;
        profile = value;
        MediaPane.SetSource(value?.Media);
        if (titles is not null)
            foreach (var slot in titles.Slots)
            {
                slot.PropertyChanged -= MediaTextChanged;
                slot.PropertyChanged += MediaTextChanged;
            }
        CategoryList.Items.OfType<CategoryItem>().FirstOrDefault(item => item.Name == LordOptionGroups.Media)
            ?.SetMediaCount(MediaPane.EventCount);
        if (profileCard?.Content is ProfileCard card && (card.Profile != value || card.Titles != titles))
            profileCard.Content = card with { Profile = value, Titles = titles };
        if (document is null && profile is not null) RefreshProfileOnly(currentCategory);
    }

    public void Locate(string path)
    {
        if (!path.StartsWith("lord.", StringComparison.Ordinal) ||
            LordSchema.Fields.FirstOrDefault(field => field.Id == path[5..].Split('[', 2)[0]) is not { } match)
            return;

        ClearFilters();
        string category = LordOptionGroups.CategoryOf(match);
        groupExpansion[(category, LordOptionGroups.For(match))] = true;
        arrayExpansion[match.Id] = true;
        RefreshFields(category);
        int? slot = path.IndexOf('[') is var bracket && bracket >= 0 && path.EndsWith(']') &&
            int.TryParse(path.AsSpan(bracket + 1, path.Length - bracket - 2), out int index) ? index : null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (inputs.FirstOrDefault(input => input.Field.Id == match.Id && input.Index == slot)?.Control is { } control)
            {
                control.BringIntoView();
                control.Focus();
            }
            else
                fieldElements.GetValueOrDefault(match.Id)?.BringIntoView();
        }));
    }

    private void ClearFilters()
    {
        refreshing = true;
        SearchBox.Clear();
        OnlyChanged.IsChecked = false;
        refreshing = false;
    }

    private void RefreshFields(string? preferredCategory = null, bool resetScroll = false, bool rememberInputs = true)
    {
        if (document is null)
        {
            if (profile is not null) RefreshProfileOnly(preferredCategory);
            return;
        }

        if (rememberInputs) RememberInputs();

        bool wasRefreshing = refreshing;
        refreshing = true;
        try
        {
            DocumentName.Text = document.Title;
            DocumentName.ToolTip = document.FilePath;
            BaselineName.Text = $"对比来源 · {comparisonLabel}";
            string query = SearchBox.Text.Trim();
            bool filtering = query.Length > 0 || OnlyChanged.IsChecked == true;
            var match = LordSchema.Fields.Where(field =>
                (field.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || field.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                field.Aliases.Contains(query, StringComparison.OrdinalIgnoreCase) || field.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                LordOptionGroups.CategoryOf(field).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                LordOptionGroups.For(field).Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (OnlyChanged.IsChecked != true || DiffersFromComparison(field))).ToLookup(LordOptionGroups.CategoryOf);

            var categories = LordOptionGroups.Categories.Concat(match.Select(group => group.Key)).Distinct()
                .Where(category => match.Contains(category))
                .Select(category => new CategoryItem(category, match[category].Count(),
                    category == LordOptionGroups.Media ? MediaPane.EventCount : 0)).ToArray();
            string? last = currentCategory;
            var selected = categories.FirstOrDefault(item => item.Name == (preferredCategory ?? currentCategory)) ?? categories.FirstOrDefault();
            currentCategory = selected?.Name;
            CategoryList.ItemsSource = categories;
            CategoryList.SelectedItem = selected;
            CategoryTitle.Text = selected?.Name ?? "领主参数";
            NoField.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
            MediaPane.Visibility = currentCategory == LordOptionGroups.Media ? Visibility.Visible : Visibility.Collapsed;

            double scroll = last == currentCategory && !resetScroll ? FieldScroll.VerticalOffset : 0;
            InputsPanel.Children.Clear();
            profileCard = null;
            inputs.Clear();
            flags.Clear();
            fieldElements.Clear();
            groups.Clear();
            FieldError.Text = "";
            if (currentCategory is { } category)
                foreach (var group in match[category].GroupBy(LordOptionGroups.For))
                    AddGroup(category, group, filtering);

            UpdateGroupsButton();
            FieldScroll.ScrollToVerticalOffset(scroll);
        }
        finally { refreshing = wasRefreshing; }
    }

    private void AddGroup(string category, IGrouping<string, LordField> fields, bool filtering)
    {
        var key = (category, fields.Key);
        bool isProfile = fields.Key == LordOptionGroups.Profile;
        var form = new StackPanel { Margin = isProfile ? new Thickness(0, 3, 0, 4) : new Thickness(8, 3, 8, 4) };
        bool singleArray = fields.Count() == 1 && fields.Single().Length > 0;
        if (category == "招募策略" && fields.Any(field => field.Id != "troop_production_rate"))
            form.Children.Add(new TextBlock { Text = "弱、普通、强各自计算。防御／骚扰／攻城填 75／15／5 时，防御的初始占比是 75 ÷ 95，约为 79%。同一势态的三项全为 0 时，由游戏的内置条件决定。",
                Style = (Style)FindResource("MutedLabel"), Margin = new Thickness(0, 1, 0, 5) });
        foreach (LordField field in fields)
            form.Children.Add(CreateField(field, singleArray));

        FrameworkElement content = form;
        if (isProfile)
        {
            profileCard = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ContentTemplate = (DataTemplate)FindResource("LordProfileCard"),
                Content = new ProfileCard(profile, titles, form) };
            content = profileCard;
        }
        var expander = new Expander
        {
            Header = fields.Key,
            Content = content,
            Style = (Style)FindResource("InspectorSection"),
            IsExpanded = filtering || groupExpansion.GetValueOrDefault(key, true),
            Margin = new Thickness(0)
        };
        expander.Expanded += (_, e) => GroupExpansionChanged(e, expander, key);
        expander.Collapsed += (_, e) => GroupExpansionChanged(e, expander, key);
        groups.Add(expander);
        InputsPanel.Children.Add(new Border
        {
            Child = expander, BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(4)
        });
    }

    private void GroupExpansionChanged(RoutedEventArgs args, Expander expander, (string Category, string Group) key)
    {
        if (!ReferenceEquals(args.OriginalSource, expander))
            return;
        groupExpansion[key] = expander.IsExpanded;
        UpdateGroupsButton();
    }

    private void UpdateGroupsButton()
    {
        ToggleGroups.IsEnabled = groups.Count > 0;
        ToggleGroups.Content = groups.Count > 0 && groups.All(group => group.IsExpanded) ? "收起全部" : "展开全部";
    }

    private void ToggleGroupsClick(object sender, RoutedEventArgs e)
    {
        bool expand = groups.Any(group => !group.IsExpanded);
        foreach (var group in groups)
            group.IsExpanded = expand;
    }

    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || CategoryList.SelectedItem is not CategoryItem category)
            return;

        refreshing = true;
        try
        {
            RememberInputs();
            RefreshFields(category.Name);
        }
        finally { refreshing = false; }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (!refreshing && document is not null)
            RefreshFields(resetScroll: true);
    }

    private FrameworkElement CreateField(LordField field, bool singleArray)
    {
        var region = new StackPanel { Margin = new Thickness(0, 4, 0, 5) };
        fieldElements.Add(field.Id, region);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        label.Children.Add(new TextBlock { Text = field.Label, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(new TextBlock { Text = field.Id, Style = (Style)FindResource("CodeLabel"), TextTrimming = TextTrimming.CharacterEllipsis });
        SetFieldHelp(region, field);
        SetFieldHelp(label, field);

        if (field.Length == 0 && field.Id != "use_improved_sieging")
        {
            var input = CreateInput(field, null, field.Label);
            AddValueRow(region, label, input, field, null);
            AddFieldDescription(region, field);
            return region;
        }

        var headline = new DockPanel();
        var restore = RestoreButton(field);
        DockPanel.SetDock(restore, Dock.Right);
        headline.Children.Add(restore);
        headline.Children.Add(label);
        region.Children.Add(headline);
        AddFieldDescription(region, field);

        if (field.Id == "use_improved_sieging")
        {
            int bits = document!.Value(field.Id) ?? 0;
            var options = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
            AddFlag("改进攻城", 1, "控制城墙、塔楼和城门相关的攻城逻辑（原始位 0x1）。可与「更激进攻城」同时启用。");
            AddFlag("更激进攻城", 2, "在部分条件下允许调动更多兵力，并调整单位对附近建筑的攻击倾向（原始位 0x2）。");
            region.Children.Add(options);
            region.Children.Add(new TextBlock { Text = $"原始位掩码  0x{bits:X}", Style = (Style)FindResource("CodeLabel") });
            return region;

            void AddFlag(string name, int mask, string help)
            {
                bool value = (bits & mask) != 0;
                var check = new CheckBox { Content = name, IsChecked = value, Margin = new Thickness(0, 0, 13, 4), ToolTip = help };
                if (inputDraft.TryGetValue(field.Id, out var draft) && int.TryParse(draft.Text, out int draftBits)) check.IsChecked = (draftBits & mask) != 0;
                check.Checked += (_, _) => NotifyPending();
                check.Unchecked += (_, _) => NotifyPending();
                flags.Add((mask, value, check));
                options.Children.Add(check);
            }
        }

        var slots = new StackPanel { Margin = new Thickness(0, 5, 0, 2) };
        var order = EditableSlots(field);
        foreach (int index in order)
        {
            string title = LordSchema.SlotLabel(field, index);
            AddValueRow(slots, new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
                CreateInput(field, index, title), field, index);
        }
        if (singleArray || order.Count <= 3)
            region.Children.Add(slots);
        else
        {
            var expander = new Expander
            {
                Header = $"编辑 {order.Count} 个槽", Content = slots, Style = (Style)FindResource("InspectorSection"),
                IsExpanded = arrayExpansion.GetValueOrDefault(field.Id), Margin = new Thickness(0, 4, 0, 0)
            };
            expander.Expanded += (_, _) => arrayExpansion[field.Id] = true;
            expander.Collapsed += (_, _) => arrayExpansion[field.Id] = false;
            region.Children.Add(expander);
        }
        return region;
    }

    private void AddFieldDescription(Panel region, LordField field)
    {
        var detail = new TextBlock { Text = field.Description, TextWrapping = TextWrapping.Wrap,
            Style = (Style)FindResource("MutedLabel"), Margin = new Thickness(0, 1, 0, 4) };
        detail.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked))
        {
            Source = ShowHelp,
            Converter = HelpVisibility
        });
        region.Children.Add(detail);
    }

    private void AddValueRow(Panel parent, FrameworkElement label, SlotInput input, LordField field, int? slot)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        bool compact = LordOptionGroups.For(field) == LordOptionGroups.Profile;
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = compact ? 62 : 75 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star), MinWidth = compact ? 75 : 118 });
        if (slot is null)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (slot is not null)
            SetFieldHelp(label, field, slot);
        row.Children.Add(label);
        var value = new StackPanel();
        value.Children.Add(input.Editor);
        int? original = Value(document!, field, slot), baseline = Value(comparison!, field, slot);
        if (original != baseline)
            value.Children.Add(new TextBlock { Text = $"比较值 · {FormatValue(field, baseline)}", Style = (Style)FindResource("CodeLabel") });
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        if (slot is null)
        {
            var restore = RestoreButton(field);
            Grid.SetColumn(restore, 2);
            row.Children.Add(restore);
        }
        parent.Children.Add(row);
    }

    private Button RestoreButton(LordField field)
    {
        bool visibleOnly = HasHiddenSlots(field);
        var restore = new Button
        {
            Content = "还原", ToolTip = visibleOnly ? "将显示的兵种数量还原为比较值" : "还原此参数的比较值", Style = (Style)FindResource("QuietButton"),
            Margin = new Thickness(5, 0, 0, 0), Padding = new Thickness(6, 3, 6, 3), VerticalAlignment = VerticalAlignment.Top,
            IsEnabled = visibleOnly ? StartingTroopRestorations(field).Length > 0 : DiffersFromComparison(field)
        };
        restore.Click += (_, _) =>
        {
            if (!TryApply())
                return;
            if (visibleOnly)
            {
                var changes = StartingTroopRestorations(field);
                if (changes.Length > 0)
                    document!.SetValues(field, changes);
            }
            else
                document!.RestoreField(comparison!, field.Id);
        };
        return restore;
    }

    private static bool HasHiddenSlots(LordField field) =>
        field.Id is "starting_troops_normal" or "starting_troops_crusader" or "starting_troops_deathmatch";

    private static IReadOnlyList<int> EditableSlots(LordField field) => field.Length == 3 ? [1, 0, 2] :
        Enumerable.Range(0, field.Length).Where(index => !HasHiddenSlots(field) || index is not (7 or 17 or 18 or 19)).ToArray();

    private bool DiffersFromComparison(LordField field) => inputDraft.Values.Any(value => value.Id == field.Id) || (HasHiddenSlots(field)
        ? EditableSlots(field).Any(index => document!.Value(field.Id, index) != comparison!.Value(field.Id, index))
        : !document!.FieldEquals(comparison!, field.Id));

    private (int? Index, int Value)[] StartingTroopRestorations(LordField field) => EditableSlots(field)
        .Select(index => (Index: index, Value: comparison!.Value(field.Id, index)))
        .Where(slot => slot.Value is int value && document!.Value(field.Id, slot.Index) != value)
        .Select(slot => ((int?)slot.Index, slot.Value.GetValueOrDefault())).ToArray();

    public bool ApplyPending()
    {
        RememberInputs();
        if (document is null)
            return false;
        var edits = ParseDraftEdits(inputDraft.Values).ToArray();
        FieldError.Text = "";
        if (edits.Length == 0)
            return false;
        inputDraft.Clear();
        document.SetEdits(edits);
        PendingChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal void SaveMediaText() => PrepareMediaTextSave()?.Invoke();

    internal Action? PrepareMediaTextSave()
    {
        if (profile?.Media is not { } source)
            return null;
        LordMediaText[] edits = PendingMediaEdits().ToArray();
        if (edits.Length == 0)
            return null;
        string original = source.Deployment.ReadMediaText(source.Name);
        string text = original;
        foreach (var edit in edits)
            text = edit.ApplyTo(text);
        return () =>
        {
            if (text != original)
                source.Deployment.SaveMediaText(source.Name, text, original);
            source.Workspace?.CaptureFiles(["media/text.txt"]);
            foreach (var edit in edits)
                edit.Accept();
        };
    }

    private IEnumerable<LordMediaText> PendingMediaEdits() => (titles?.Edits ?? []).Concat(MediaPane.SubtitleEdits);

    internal bool ConfirmMediaChanges()
    {
        if (!PendingMediaEdits().Any())
            return true;
        switch (WorkspaceMessageBox.Show(Window.GetWindow(this), "是否保存当前自定义领主的称号和字幕修改？", "未保存的称号和字幕",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question))
        {
            case MessageBoxResult.Yes:
                SaveMediaText();
                return true;
            case MessageBoxResult.No:
                return true;
            default:
                return false;
        }
    }

    private bool TryApply()
    {
        try
        {
            ApplyPending();
            return true;
        }
        catch (FormatException exception)
        {
            FieldError.Text = exception.Message;
            return false;
        }
    }

    private void CompareClick(object sender, RoutedEventArgs e)
    {
        if (!TryApply())
            return;
        var picker = new OpenFileDialog { Filter = "领主行为|*.lordjson", Title = "选择比较文件" };
        if (WorkspaceMessageBox.ShowDialog(picker, Window.GetWindow(this)) != true)
            return;
        try
        {
            comparison = LordDocument.Load(picker.FileName);
            comparisonLabel = comparison.Title;
            ComparisonChanged?.Invoke(this, EventArgs.Empty);
            RefreshFields();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            FieldError.Text = error.Message;
        }
    }

    private static int? Value(LordDocument source, LordField field, int? slot) =>
        slot is int index ? source.Value(field.Id, index) : source.Value(field.Id);

}
