using System.Windows;

namespace Nephren.Desktop;

internal static class WorkspaceMessageBox
{
    private static int depth;
    private static int nativePromptDepth;
    private static readonly List<PeerScope> scopes = [];
    internal static bool IsShowing => depth > 0;
    internal static bool CanInteractWith(Window? window) => !IsShowing || nativePromptDepth == 0 && window is { IsVisible: true, IsEnabled: true } && ReferenceEquals(scopes.LastOrDefault()?.Owner, window);

    internal static IDisposable BlockPeers(Window? owner) => new PeerScope(owner);

    internal static bool? ShowDialog(Microsoft.Win32.CommonDialog dialog, Window? owner)
    {
        using var peers = BlockPeers(owner);
        nativePromptDepth++;
        try { return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner); }
        finally { nativePromptDepth--; }
    }

    internal static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons,
        MessageBoxImage image, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        using var scope = BlockPeers(owner);
        nativePromptDepth++;
        try { return owner is null ? MessageBox.Show(text, caption, buttons, image, defaultResult)
            : MessageBox.Show(owner, text, caption, buttons, image, defaultResult); }
        finally { nativePromptDepth--; }
    }

    private sealed class PeerScope : IDisposable
    {
        private readonly Window[] peers;
        internal Window? Owner { get; }
        private bool disposed;
        internal PeerScope(Window? owner)
        {
            Owner = owner;
            peers = Application.Current.Windows.Cast<Window>().Where(window => window != owner && window.IsEnabled).ToArray();
            depth++;
            scopes.Add(this);
            foreach (var window in peers) window.IsEnabled = false;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var window in peers) window.IsEnabled = true;
            depth--;
            scopes.Remove(this);
        }
    }
}
