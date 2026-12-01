using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

internal static partial class PackageSmoke
{
    private sealed class SmokeEvidence : IDisposable
    {
        private readonly string directory;
        private readonly List<object> stages = [];
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private string outcome = "incomplete";
        private readonly string? failStage;
        internal nint Window { get; set; }
        internal SmokeEvidence(string root, string scenario, int iteration, string? failStage)
        {
            this.failStage = failStage;
            directory = Path.Combine(Path.GetFullPath(root), scenario + "-" + iteration.ToString("D3") + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);
        }
        internal void Stage(string name, object? detail = null)
        {
            stages.Add(new { name, elapsedMs = clock.ElapsedMilliseconds, utc = DateTime.UtcNow, detail });
            if (name == failStage) throw new IOException("Deliberate package evidence self-test: " + name);
        }
        internal void Complete() => outcome = "passed";
        internal void Fail(Process? process, string fixture, Exception error)
        {
            outcome = "failed";
            Stage("failure", new { error = error.ToString(), processId = process?.Id });
            if (Window == 0 && process is not null && !process.HasExited)
                TryEvidence("window", () => EnumWindows((candidate, _) =>
                {
                    GetWindowThreadProcessId(candidate, out uint owner);
                    if (owner == process.Id) Window = candidate;
                    return Window == 0;
                }, 0));
            TryEvidence("controls", () =>
            {
                if (Window == 0) return;
                var element = AutomationElement.FromHandle(Window);
                var controls = element.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition).Cast<AutomationElement>().Take(500).Select(item =>
                {
                    var current = item.Current;
                    bool? selected = item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern) ? ((SelectionItemPattern)pattern).Current.IsSelected : null;
                    return new { current.AutomationId, Name = current.Name[..Math.Min(current.Name.Length, 600)], Type = current.ControlType.ProgrammaticName,
                        current.IsEnabled, current.IsOffscreen, Bounds = current.BoundingRectangle.ToString(), selected };
                }).ToArray();
                File.WriteAllText(Path.Combine(directory, "controls.json"), JsonSerializer.Serialize(new { dpi = GetDpiForWindow(Window), controls }, new JsonSerializerOptions { WriteIndented = true }));
            });
            TryEvidence("screenshot", CaptureWindow);
            TryEvidence("logs", () =>
            {
                string logs = Path.Combine(fixture, "logs");
                if (!Directory.Exists(logs)) return;
                foreach (string path in Directory.EnumerateFiles(logs, "*.jsonl")) File.Copy(path, Path.Combine(directory, Path.GetFileName(path)));
            });
            Console.Error.WriteLine("Package failure evidence: " + directory);
        }
        private void TryEvidence(string name, Action action)
        {
            try { action(); }
            catch (Exception error) { Stage("evidence-" + name + "-failed", new { error = error.Message }); }
        }
        private void CaptureWindow()
        {
            if (Window == 0 || !GetWindowRect(Window, out var bounds)) return;
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            if (width is < 1 or > 16384 || height is < 1 or > 16384) return;
            nint screen = GetDC(0), memory = 0, bitmap = 0, previous = 0;
            try
            {
                memory = CreateCompatibleDC(screen); bitmap = CreateCompatibleBitmap(screen, width, height);
                if (memory == 0 || bitmap == 0) throw new IOException("Cannot create screenshot surface.");
                previous = SelectObject(memory, bitmap);
                if (!PrintWindow(Window, memory, 2)) throw new IOException("Cannot capture test window.");
                var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
                using var output = File.Create(Path.Combine(directory, "window.png")); encoder.Save(output);
            }
            finally
            {
                if (previous != 0) SelectObject(memory, previous);
                if (bitmap != 0) DeleteObject(bitmap);
                if (memory != 0) DeleteDC(memory);
                if (screen != 0) ReleaseDC(0, screen);
            }
        }
        public void Dispose() => File.WriteAllText(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(new { outcome, elapsedMs = clock.ElapsedMilliseconds, stages }, new JsonSerializerOptions { WriteIndented = true }));
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
