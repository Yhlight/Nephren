using System.ComponentModel;
using System.IO;
using System.Text;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record LordMediaSource(LordDeployment Deployment, string Name, LordWorkspaceSession? Workspace = null)
{
    public string Directory => Deployment.MediaDirectory(Name);
}

internal sealed class LordTitles
{
    public LordTitles(LordMediaSource source)
    {
        try
        {
            string text = source.Deployment.ReadMediaText(source.Name);
            slots = CustomLordMedia.Nicknames.Select((tag, index) =>
                new LordMediaText(tag, index == 0 ? "称号" : $"称号 {index + 1}", text)).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
        {
            ReadError = $"无法读取称号。{error.Message}";
        }
    }

    private readonly LordMediaText[] slots = [];
    public bool IsLoaded => slots.Length > 0;
    public string? ReadError { get; }
    public LordMediaText? Primary => slots.FirstOrDefault();
    public IReadOnlyList<LordMediaText> Additional => IsLoaded ? slots[1..] : [];
    public bool ShowMore { get; set; }
    public IEnumerable<LordMediaText> Edits => slots.Where(slot => slot.HasChanges);
    internal IEnumerable<LordMediaText> Slots => slots;
}

internal sealed class LordMediaText : INotifyPropertyChanged
{
    private readonly string tag;
    internal string Tag => tag;
    private string original;
    private string text;

    public LordMediaText(string tag, string label, string source)
    {
        this.tag = tag;
        Label = label;
        text = original = CustomLordMedia.GetText(source, tag);
    }

    public string Label { get; }
    public string Text
    {
        get => text;
        set
        {
            if (text == value)
                return;
            text = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal bool HasChanges => Text != original;
    internal string OriginalText => original;
    internal void Accept() => Text = original = Text.Trim();

    internal string ApplyTo(string source)
    {
        string current = CustomLordMedia.GetText(source, tag);
        string edited = Text.Trim();
        if (current != original && current != edited)
            throw new IOException($"{Label}已在外部更改。请复制当前输入后重新打开领主，再处理相同条目的改动。");
        if (current == edited)
            return source;
        try { return CustomLordMedia.SetText(source, tag, edited); }
        catch (InvalidDataException error) { throw new InvalidDataException($"{Label} · {error.Message}", error); }
    }
}
