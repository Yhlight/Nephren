using System.Diagnostics;
using System.IO;
using System.Reflection;
using Nephren.Core;

namespace Nephren.Desktop;

internal static class DiagnosticLog
{
    internal static OperationLog? Sink { get; private set; }
    internal static void Initialize(string settingsPath) => Sink = new OperationLog(Path.Combine(Path.GetDirectoryName(settingsPath)!, "logs"),
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
    internal static void Error(string operation, Exception error) => Sink?.Write(Guid.NewGuid().ToString("N"), operation, error: error);
    internal sealed class Scope(string operation) : IDisposable
    {
        private readonly string id = Guid.NewGuid().ToString("N");
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private string? phase;
        private bool failed;
        internal void Report(string value)
        {
            if (phase == value) return;
            phase = value;
            Sink?.Write(id, operation + " · " + value, clock.ElapsedMilliseconds);
        }
        internal void Fail(Exception error) { failed = true; Sink?.Write(id, operation + " · 失败", clock.ElapsedMilliseconds, error); }
        public void Dispose() => Sink?.Write(id, operation + (failed ? " · 结束（失败）" : " · 完成"), clock.ElapsedMilliseconds);
    }
}
