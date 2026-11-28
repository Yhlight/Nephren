using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class LordMediaEditor : UserControl
{
    private static readonly IReadOnlyDictionary<string, (string Label, string Trigger, string? Video)> Speech = new Dictionary<string, (string, string, string?)>
    {
        ["TAUNT1"] = ("挑衅玩家 1", "领主对玩家发出的第 1 条挑衅。", "angry.webm"),
        ["TAUNT2"] = ("挑衅玩家 2", "领主对玩家发出的第 2 条挑衅。", "angry.webm"),
        ["TAUNT3"] = ("挑衅玩家 3", "领主对玩家发出的第 3 条挑衅。", "neutral.webm"),
        ["TAUNT4"] = ("挑衅玩家 4", "领主对玩家发出的第 4 条挑衅。", "angry.webm"),
        ["ANGRY_SIEGE_LOST"] = ("攻城失败撤退", "领主围攻失败，攻城部队开始撤退时。", "angry.webm"),
        ["ANGRY_CASTLE_DAMAGED"] = ("城堡遭到破坏", "领主对自己的城堡受损作出反应时。", "sad.webm"),
        ["DEFEAT"] = ("领主战败", "该领主被击败后，向其他玩家发送消息。", "sad.webm"),
        ["NERV_PRE_SIEGE"] = ("敌军规模占优", "玩家的军队比该领主的军队更大，引起其担忧时。", "neutral.webm"),
        ["NERV_WEAK"] = ("局势不利", "领主判断自己正在落败时。", "neutral.webm"),
        ["VICTORY_GOOD"] = ("战斗胜利", "领主为赢得一场战斗而夸耀时。", "happy.webm"),
        ["VICTORY_HARASS"] = ("骚扰得手", "领主为成功骚扰敌人而夸耀时。", "angry.webm"),
        ["KILL_PLAYER"] = ("击败玩家", "该领主击败玩家后发出的胜利消息。", "angry.webm"),
        ["KILL_NPC"] = ("击败其他领主", "该领主击败敌方电脑领主后发出的胜利消息。", "neutral.webm"),
        ["REQUEST_GOODS"] = ("向盟友请求物资", "该领主向玩家盟友请求物资时。", "neutral.webm"),
        ["THANK_GOODS"] = ("感谢盟友的物资", "盟友送达物资后，该领主向其致谢。", "happy.webm"),
        ["DIE_ALLY"] = ("向盟友通报战败", "该领主自己战败后，单独向玩家盟友发出消息。", "sad.webm"),
        ["CONGRATS_ON_KILL"] = ("祝贺盟友击败领主", "玩家盟友击败敌方领主时，该领主向其道贺。", "happy.webm"),
        ["BOAST_OF_KILL"] = ("向盟友夸耀击败领主", "该领主击败敌方领主后，向玩家盟友夸耀战果。", "happy.webm"),
        ["ALLY_NEED_HELP"] = ("向盟友求援", "该领主即将遭遇敌方进攻，向玩家盟友请求支援。", "neutral.webm"),
        ["ABOUT2SIEGE"] = ("告知盟友即将攻城", "该领主准备围攻敌人，向玩家盟友发出通知。", "neutral.webm"),
        ["CANT_ATTACK"] = ("因自身需要援助而无法出击", "该领主自身需要帮助，无法答应盟友的进攻请求。", "sad.webm"),
        ["WONT_ATTACK"] = ("因兵力不足拒绝出击", "该领主缺少部队，拒绝盟友的进攻请求。", "sad.webm"),
        ["CANT_HELP"] = ("因自身需要援助而无法增援", "该领主自身需要帮助，无法答应盟友的防守请求。", "sad.webm"),
        ["WONT_HELP"] = ("因兵力不足拒绝增援", "该领主缺少部队，拒绝盟友的防守请求。", "angry.webm"),
        ["NOT_SENDING_GOODS"] = ("拒绝提供物资", "该领主拒绝玩家盟友的物资请求。", "angry.webm"),
        ["SENT_GOODS"] = ("已发出物资", "该领主向玩家盟友发出物资后通知对方。", "neutral.webm"),
        ["TEAM_WINNING"] = ("向盟友通报局势占优", "该领主认为本方队伍正在获胜时。", "happy.webm"),
        ["TEAM_LOSING"] = ("向盟友通报局势不利", "该领主认为本方队伍正在落败时。", "sad.webm"),
        ["WILL_SEND_TROOPS"] = ("同意派兵增援", "该领主答应盟友的防守请求时。", "neutral.webm"),
        ["WILL_ATTACK_ENEMY"] = ("同意进攻敌人", "该领主答应盟友的进攻请求时。", "happy.webm"),
        ["ADD_PLAYER"] = ("遭遇战大厅 · 添加领主", "把该领主加入自定义遭遇战大厅时播放。", null),
        ["KICK_PLAYER"] = ("遭遇战大厅 · 移除领主", "从自定义遭遇战大厅移除此领主时播放。", null)
    };

    private static readonly string[] VideoLabels = ["愤怒表情", "高兴表情", "中性表情", "悲伤表情"];
    private LordMediaSource? source;
    private string? converterPath;
    private MediaSlot[] rows = [];
    private SoundPlayer? playing;
    private MediaSlot? playingSlot;
    private bool assigning;
    internal event RoutedEventHandler? ConverterSettingsRequested;
    internal event EventHandler? PendingChanged;
    internal bool IsBusy => assigning;
    internal IEnumerable<LordMediaText> TextSlots => rows.Select(row => row.Subtitle).OfType<LordMediaText>();
    internal void StopPreview() => StopAudio();

    public LordMediaEditor()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                StopAudio();
            else
            {
                UpdateConverterStatus();
                RefreshFiles();
            }
        };
    }

    internal void SetConverter(string? path)
    {
        converterPath = path;
        if (IsVisible && source is not null)
            UpdateConverterStatus();
    }

    internal void FocusSearch()
    {
        MediaSearch.Focus();
        MediaSearch.SelectAll();
    }

    private string? UpdateConverterStatus()
    {
        string? executable = VoiceImport.FindFfmpeg(converterPath);
        ConverterStatus.Text = executable is not null ? "可导入 WAV、MP3 等音频格式。"
            : converterPath is null ? "可直接导入 WAV。其他格式可在转码设置中启用。"
            : "之前选择的 FFmpeg 不可用。仍可直接导入 WAV。";
        ConverterStatus.ToolTip = executable;
        return executable;
    }

    private void ConverterSettingsClick(object sender, RoutedEventArgs e) => ConverterSettingsRequested?.Invoke(this, e);

    internal int EventCount => rows.Length;

    internal IEnumerable<LordMediaText> SubtitleEdits => rows.Select(row => row.Subtitle)
        .OfType<LordMediaText>().Where(subtitle => subtitle.HasChanges);

    internal void SetSource(LordMediaSource? value)
    {
        if (source == value)
        {
            RefreshFiles();
            return;
        }

        StopAudio();
        source = value;
        Unavailable.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed;
        MediaContent.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
        if (source is null)
        {
            rows = [];
            SpeechRows.ItemsSource = VideoRows.ItemsSource = null;
            return;
        }

        string? text = null;
        SetNote("");
        Run(() => text = source.Deployment.ReadMediaText(source.Name));
        string directory = source.Directory;
        var speech = CustomLordMedia.Audio.Select(file =>
        {
            string tag = Path.GetFileNameWithoutExtension(file);
            var (label, trigger, video) = Speech[tag];
            var subtitle = CustomLordMedia.Subtitles.Contains(tag) ? new LordMediaText(tag, $"字幕 · {label}", text ?? "") : null;
            if (subtitle is not null) subtitle.PropertyChanged += (_, _) => PendingChanged?.Invoke(this, EventArgs.Empty);
            string help = video is null ? trigger : $"{trigger} 默认搭配 {video}。";
            return new MediaSlot(directory, file, label, help, IsVideo: false, subtitle, CanEditText: text is not null);
        }).ToArray();
        var videos = CustomLordMedia.Video.Select((file, index) =>
            new MediaSlot(directory, file, VideoLabels[index], "搭配对应语音事件。官方示例使用 348 × 348 WebM、VP8 视频和 Vorbis 音频。",
                IsVideo: true, Subtitle: null, CanEditText: false)).ToArray();
        rows = [.. speech, .. videos];
        if (IsVisible)
            UpdateConverterStatus();
        RefreshFiles();
    }

    private void RefreshFiles()
    {
        foreach (MediaSlot row in rows)
            row.RefreshFile();
        Availability.Text = $"语音 {rows.Count(row => !row.IsVideo && row.Installed)} / {CustomLordMedia.Audio.Count}"
            + $" · 视频 {rows.Count(row => row.IsVideo && row.Installed)} / {CustomLordMedia.Video.Count}";
        ApplyFilters();
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && source is not null)
            ApplyFilters();
    }

    private void ApplyFilters()
    {
        string query = MediaSearch.Text.Trim();
        var matching = rows.Where(row => (OnlyMissing.IsChecked != true || !row.Installed) &&
            (row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || row.File.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Help.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        var voice = matching.Where(row => !row.IsVideo).ToArray();
        var video = matching.Where(row => row.IsVideo).ToArray();
        SpeechRows.ItemsSource = voice;
        VideoRows.ItemsSource = video;
        SpeechSection.Visibility = voice.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        VideoSection.Visibility = video.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoMatches.Visibility = matching.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ImportClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (source is null || assigning)
            return;
        var picker = new OpenFolderDialog { Title = "选择存放语音 WAV 的文件夹" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true)
            return;
        var (added, existing) = source.Deployment.ImportSpeechFolder(source.Name, picker.FolderName);
        RefreshFiles();
        source.Workspace?.Capture("批量导入语音");
        SetNote($"已暂存 {added} 条语音，保留 {existing} 条已有语音。保存全部后写入领主目录。");
        PendingChanged?.Invoke(this, EventArgs.Empty);
    });

    private void OpenDirectoryClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (source is null)
            return;
        Directory.CreateDirectory(source.Directory);
        Process.Start(new ProcessStartInfo(source.Directory) { UseShellExecute = true });
    });

    private async void AssignClick(object sender, RoutedEventArgs e)
    {
        if (assigning || source is not { } ownerSource || sender is not FrameworkElement { DataContext: MediaSlot slot })
            return;
        var owner = Window.GetWindow(this);
        string audioFilter = UpdateConverterStatus() is null ? VoiceImport.WaveFilter : VoiceImport.AudioFilter;
        var picker = new OpenFileDialog { Title = "为 " + slot.File + " 选择素材",
            Filter = slot.IsVideo ? "WebM 视频|*.webm" : audioFilter };
        if (picker.ShowDialog(owner) != true)
            return;
        bool replacing = File.Exists(slot.Path);
        if (replacing && WorkspaceMessageBox.Show(owner, $"替换 {slot.File}？", "替换领主素材",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (playingSlot == slot)
            StopAudio();

        assigning = true;
        slot.SetMessage("正在导入…");
        try
        {
            if (slot.IsVideo)
                await Task.Run(() => ownerSource.Deployment.AssignMedia(ownerSource.Name, slot.File, picker.FileName, replacing));
            else
                await VoiceImport.AssignAsync(ownerSource.Deployment, ownerSource.Name, slot.File, picker.FileName, replacing, converterPath);
            slot.SetMessage("");
            if (source == ownerSource)
            {
                RefreshFiles();
                ownerSource.Workspace?.Capture("导入 " + slot.File);
                SetNote($"已暂存 {slot.File}，保存全部后生效。");
                PendingChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception error) when (IsMediaError(error))
        {
            slot.SetMessage(error.Message);
        }
        finally
        {
            assigning = false;
        }
    }

    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MediaSlot slot })
            Run(() => Preview(slot), slot);
    }

    private void RemoveClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (assigning || source?.Workspace is not { } workspace || sender is not FrameworkElement { DataContext: MediaSlot slot }) return;
        StopAudio();
        if (!workspace.Owns(slot.Path)) throw new InvalidOperationException("素材不属于当前工作副本。");
        File.Delete(slot.Path);
        workspace.Capture("移除 " + slot.File);
        RefreshFiles();
        SetNote($"已暂存移除 {slot.File}。可撤销；保存后不再提供这份自定义素材。");
        PendingChanged?.Invoke(this, EventArgs.Empty);
    });

    private void RestoreClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (assigning || source?.Workspace is not { } workspace || sender is not FrameworkElement { DataContext: MediaSlot slot }) return;
        StopAudio();
        string relative = "media/" + slot.File;
        var baseline = workspace.Baseline.FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
        if (baseline is not null) workspace.RestoreFile(baseline.Id);
        else if (WorkspaceCommitService.ArchivedFiles(workspace.DataDirectory, workspace.OriginalName ?? workspace.Name)
                     .FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase)) is { } archived)
            workspace.PutFile(relative, File.ReadAllBytes(archived.ContentPath));
        else { SetNote("此槽位没有可恢复的已保存版本。"); return; }
        RefreshFiles();
        SetNote("已暂存恢复，保存全部后生效。");
        PendingChanged?.Invoke(this, EventArgs.Empty);
    });

    private void Preview(MediaSlot slot)
    {
        slot.SetMessage("");
        if (!File.Exists(slot.Path))
        {
            RefreshFiles();
            slot.SetMessage("文件已移除。");
            return;
        }
        if (slot.IsVideo)
        {
            try { Process.Start(new ProcessStartInfo(slot.Path) { UseShellExecute = true }); }
            catch (Win32Exception error)
            {
                throw new InvalidOperationException("无法用系统播放器打开此视频。可从素材目录用支持 WebM 的播放器预览。", error);
            }
            return;
        }

        StopAudio();
        var player = new SoundPlayer(slot.Path);
        try
        {
            player.Load();
            player.Play();
            playing = player;
            playingSlot = slot;
            slot.SetPlaying(true);
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    private void StopClick(object sender, RoutedEventArgs e) => StopAudio();

    private void StopAudio()
    {
        playing?.Stop();
        playing?.Dispose();
        playing = null;
        playingSlot?.SetPlaying(false);
        playingSlot = null;
    }

    private void SetNote(string message, bool error = false)
    {
        Note.Foreground = (Brush)FindResource(error ? "Error" : "Muted");
        Note.Text = message;
        Note.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Run(Action action, MediaSlot? slot = null)
    {
        try { action(); }
        catch (Exception error) when (IsMediaError(error))
        {
            if (slot is null)
                SetNote(error.Message, error: true);
            else
                slot.SetMessage(error.Message);
        }
    }

    private static bool IsMediaError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        InvalidOperationException or Win32Exception or DecoderFallbackException;

    private sealed record MediaSlot(string Directory, string File, string Label, string Help, bool IsVideo, LordMediaText? Subtitle, bool CanEditText)
        : INotifyPropertyChanged
    {
        private bool playing;
        public string Path { get; } = System.IO.Path.Combine(Directory, File);
        public bool Installed { get; private set; }
        public string Status => $"{File} · {(Installed ? "已安装" : "尚无素材")}";
        public string AssignLabel => Installed ? "替换…" : "选择文件…";
        public string AssignHelp => IsVideo ? $"为{Label}选择 WebM 文件，建议 348 × 348。"
            : $"为「{Label}」选择录音。WAV 直接导入，MP3 等格式可通过 FFmpeg 转换。";
        public string PreviewLabel => IsVideo ? "预览视频" : "试听";
        public string PreviewHelp => IsVideo ? $"用系统播放器预览{Label}。" : $"试听「{Label}」。";
        public Visibility StopVisibility => playing ? Visibility.Visible : Visibility.Collapsed;
        public string Message { get; private set; } = "";
        public Visibility MessageVisibility => Message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshFile()
        {
            bool exists = System.IO.File.Exists(Path);
            if (exists == Installed)
                return;
            Installed = exists;
            Notify(nameof(Installed), nameof(Status), nameof(AssignLabel));
        }

        public void SetPlaying(bool value)
        {
            playing = value;
            Notify(nameof(StopVisibility));
        }

        public void SetMessage(string message)
        {
            Message = message;
            Notify(nameof(Message), nameof(MessageVisibility));
        }

        private void Notify(params string[] properties)
        {
            foreach (string property in properties)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
