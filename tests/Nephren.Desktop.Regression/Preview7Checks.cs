using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;
using System.Windows.Controls;

internal static partial class DesktopRegression
{
    private static T Operation<T>(MainWindow window, string title, Func<IProgress<WorkspaceOperationProgress>, Task<T>> action)
    {
        Type type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.OperationWindow")!;
        var method = type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(candidate => candidate.Name == "Run" && candidate.IsGenericMethodDefinition).MakeGenericMethod(typeof(T));
        try { return (T)method.Invoke(null, [window, title, action])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }

    private static void BackgroundSave(MainWindow window, LordWorkspaceSession session, string root)
    {
        int uiThread = Environment.CurrentManagedThreadId, ticks = 0, worker = 0;
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        HpInput(window).Text = "155";
        var service = (WorkspaceCommitService)Field(window, "workspaceCommit")!;
        service.CommitStep = _ => { worker = Environment.CurrentManagedThreadId; Thread.Sleep(50); };
        bool wrongNotification = false;
        session.Changed += (_, _) => wrongNotification |= Environment.CurrentManagedThreadId != uiThread;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            Assert(window.IsEnabled && !((FrameworkElement)Field(window, "LordPane")!).IsEnabled && !((FrameworkElement)Field(window, "CastlePane")!).IsEnabled,
                "Saving did not lock the owning editors or unnecessarily blocked workspace navigation.");
            Assert(!((ContentControl)Field(detached, "EditorHost")!).IsEnabled, "The owning detached editor stayed editable during its save.");
            var cancel = new System.ComponentModel.CancelEventArgs();
            Call(window, "WindowClosing", window, cancel);
            Assert(cancel.Cancel, "Main window could close during a write.");
        };
        timer.Start();
        try { Assert((bool)Call(window, "SaveWorkspace")!, "Background Save All canceled."); }
        finally { timer.Stop(); service.CommitStep = null; }
        Assert(ticks > 0 && worker != 0 && worker != uiThread, $"Save did not run in the background with a live Dispatcher: ticks={ticks}, worker={worker}, UI={uiThread}.");
        Assert(!wrongNotification && !session.IsDirty && window.IsEnabled && detached.IsEnabled, "Background completion used the wrong thread or lost the save point.");
        detached.Close();
    }

    private static void BackgroundFailure(MainWindow window, LordWorkspaceSession session, string root)
    {
        bool failed = false;
        try
        {
            Operation<bool>(window, "fixture failure", async progress =>
            {
                progress.Report(new("fixture phase"));
                await Task.Delay(30);
                throw new IOException("deliberate output failure");
            });
        }
        catch (IOException) { failed = true; }
        Assert(failed && window.IsEnabled, "Failure left the owner blocked or swallowed the error.");
        var log = Directory.GetFiles(Path.Combine(root, "logs"), "*.jsonl").SelectMany(File.ReadAllLines);
        Assert(log.Any(line => line.Contains("deliberate output failure")), "Background failure did not reach the local log.");
        Assert(Operation(window, "fixture retry", _ => Task.FromResult(7)) == 7, "A failed operation prevented retry.");
    }

    private static void AudioConversion(MainWindow window, LordWorkspaceSession session, string root)
    {
        Type type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.VoiceImport")!;
        MethodInfo read = type.GetMethod("ReadNormalizedAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Task<byte[]> Read(string path, string converter) => (Task<byte[]>)read.Invoke(null, [path, converter])!;
        byte[] wave = Convert.FromHexString("524946462600000057415645666d7420100000000100010044ac0000885801000200100064617461020000000000");
        string input = Path.Combine(root, "standard.wav"), missing = Path.Combine(root, "missing/ffmpeg.exe");
        File.WriteAllBytes(input, wave);
        byte[] bytes = Operation(window, "standard audio fixture", _ => Read(input, missing));
        Assert(bytes.SequenceEqual(wave), "Standard WAV required a converter or changed bytes.");
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 48000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 96000);
        File.WriteAllBytes(input, wave);
        foreach (string converter in new[] { missing, Path.Combine(root, "ffmpeg.exe") })
        {
            if (converter != missing) File.Copy(Environment.ProcessPath!, converter);
            bool rejected = false;
            try { Operation(window, "invalid converter fixture", _ => Read(input, converter)); }
            catch (Exception error) when (error is IOException or InvalidDataException) { rejected = true; }
            Assert(rejected && File.ReadAllBytes(input).SequenceEqual(wave), "Missing/failed conversion changed the source or reported success.");
        }
        string? ffmpeg = (string?)type.GetMethod("FindFfmpeg", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [null]);
        if (ffmpeg is not null)
        {
            byte[] legacy = new byte[96044]; wave.CopyTo(legacy, 0);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(4), (uint)legacy.Length - 8);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(40), (uint)legacy.Length - 44);
            File.WriteAllBytes(input, legacy);
            byte[] normalized = Operation(window, "real FFmpeg fixture", _ => Read(input, ffmpeg));
            Assert(WaveInspection.Inspect(normalized).Status == WaveStatus.Standard && File.ReadAllBytes(input).SequenceEqual(legacy), "Real conversion failed or changed its input.");
            session.PutFile("media/TAUNT1.wav", legacy);
            HpInput(window).Text = "pending-invalid";
            object editor = Field(window, "LordPane")!, media = Field(editor, "MediaPane")!;
            media.GetType().GetField("converterPath", Hidden)!.SetValue(media, ffmpeg);
            object slot = ((System.Collections.IEnumerable)Field(media, "rows")!).Cast<object>().Single(row => (string)row.GetType().GetProperty("File")!.GetValue(row)! == "TAUNT1.wav");
            Call(media, "NormalizeClick", new Button { DataContext = slot }, new RoutedEventArgs());
            Assert(WaveInspection.Inspect(File.ReadAllBytes(session.Resolve("media/TAUNT1.wav"))).Status == WaveStatus.Standard, "Media action did not stage normalized output.");
            Assert(HpInput(window).Text == "pending-invalid", "Normalization discarded another field's raw input.");
            session.Undo();
            Assert(File.ReadAllBytes(session.Resolve("media/TAUNT1.wav")).SequenceEqual(legacy), "Normalization was not one undo step.");
            Console.WriteLine("INFO Real FFmpeg normalization and media action verified.");
        }
        else Console.WriteLine("INFO Real FFmpeg integration skipped; missing/failed converter paths verified.");
    }

    private static void StandaloneSave(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "ReleaseWorkspace");
        string path = Path.Combine(root, "standalone.aivjson");
        var doc = CastleDocument.New(); doc.Save(path);
        Call(window, "SetCastle", doc, null, true, null);
        doc.SetPauseDelay(120);
        int uiThread = Environment.CurrentManagedThreadId;
        bool wrongThread = false;
        doc.Changed += (_, _) => wrongThread |= Environment.CurrentManagedThreadId != uiThread;
        Assert((bool)Call(window, "Save", doc, false)!, "Standalone save canceled.");
        Assert(!doc.IsDirty && !wrongThread && CastleDocument.Load(path).PauseDelay == 120, "Standalone save completed on the wrong thread or lost data.");
        Call(window, "SetCastle", null, null, false, null);
    }
}
