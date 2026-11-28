using System.ComponentModel;

namespace Nephren.Desktop;

internal sealed class OptionSection(string title, bool expanded = false) : INotifyPropertyChanged
{
    private bool isExpanded = expanded;

    public string Title { get; } = title;

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value)
                return;
            isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
