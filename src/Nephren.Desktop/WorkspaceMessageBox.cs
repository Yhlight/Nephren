using System.Windows;

namespace Nephren.Desktop;

internal static class WorkspaceMessageBox
{
    private static int depth;
    internal static bool IsShowing => depth > 0;

    internal static IDisposable BlockPeers(Window? owner) => new PeerScope(owner);

    internal static bool? ShowDialog(Microsoft.Win32.CommonDialog dialog, Window? owner)
    {
        using var peers = BlockPeers(owner);
        return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }

    internal static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons,
        MessageBoxImage image, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        using var scope = BlockPeers(owner);
        return owner is null ? MessageBox.Show(text, caption, buttons, image, defaultResult)
            : MessageBox.Show(owner, text, caption, buttons, image, defaultResult);
    }

    private sealed class PeerScope : IDisposable
    {
        private readonly Window[] peers;
        private bool disposed;
        internal PeerScope(Window? owner)
        {
            peers = Application.Current.Windows.Cast<Window>().Where(window => window != owner && window.IsEnabled).ToArray();
            depth++;
            foreach (var window in peers) window.IsEnabled = false;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var window in peers) window.IsEnabled = true;
            depth--;
        }
    }
}
