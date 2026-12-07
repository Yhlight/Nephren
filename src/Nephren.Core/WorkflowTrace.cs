using System.Collections.Concurrent;
using System.Diagnostics;

namespace Nephren.Core;

public sealed record WorkflowTiming(string Phase,Guid? Target,double Milliseconds);

/// <summary>Opt-in diagnostics, with no paths, media or documents retained in the collector.</summary>
public static class WorkflowTrace
{
    private static readonly AsyncLocal<CaptureScope?> current=new();
    public sealed class CaptureScope : IDisposable
    {
        private readonly CaptureScope? previous=current.Value;
        private readonly ConcurrentQueue<WorkflowTiming> timings=new();
        private bool disposed;
        internal CaptureScope() { current.Value=this; }
        public IReadOnlyList<WorkflowTiming> Records=>timings.ToArray();
        internal void Add(WorkflowTiming timing)=>timings.Enqueue(timing);
        public void Dispose() { if(disposed) return;current.Value=previous;disposed=true; }
    }
    private sealed class Span(CaptureScope target,string phase,Guid? owner) : IDisposable
    {
        private readonly long start=Stopwatch.GetTimestamp();
        private int disposed;
        public void Dispose() { if(Interlocked.Exchange(ref disposed,1)==0) target.Add(new(phase,owner,Stopwatch.GetElapsedTime(start).TotalMilliseconds)); }
    }
    private sealed class Empty : IDisposable { internal static Empty Instance { get; }=new();public void Dispose() { } }
    public static CaptureScope Capture()=>new();
    public static IDisposable Step(string phase,Guid? target=null)=>current.Value is { } capture ? new Span(capture,phase,target) : Empty.Instance;
}
