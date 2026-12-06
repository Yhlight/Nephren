using System.Windows.Threading;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class LordEditor
{
    private int viewRevision;
    internal LordViewState CaptureView() => new(currentCategory, SearchBox.Text, OnlyChanged.IsChecked == true,
        ShowHelp.IsChecked == true, FieldScroll.VerticalOffset);
    internal void RestoreView(LordViewState view)
    {
        int revision = ++viewRevision;
        bool previous = refreshing; refreshing = true;
        try { SearchBox.Text = view.Search; OnlyChanged.IsChecked = view.OnlyChanged; ShowHelp.IsChecked = view.ShowHelp; }
        finally { refreshing = previous; }
        RefreshFields(view.Category, rememberInputs: false);
        FieldScroll.ScrollToVerticalOffset(view.Scroll);
        Dispatcher.BeginInvoke(() => { if (revision == viewRevision) FieldScroll.ScrollToVerticalOffset(view.Scroll); }, DispatcherPriority.Loaded);
    }
}
