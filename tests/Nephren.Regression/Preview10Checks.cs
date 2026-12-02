using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nephren.Core;

internal static class Preview10Checks
{
    private static void Assert(bool condition,string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T:Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
    private static EnvironmentRequest Request(string root) => new(null,Path.Combine(root,"data"),Path.Combine(root,"settings"),Path.Combine(root,"settings","workspaces"),null,true);
    internal static void Offline(string root)
    {
        var request = Request(root);
        string[] before = Directory.GetFiles(root,"*",SearchOption.AllDirectories);
        var report = EnvironmentDiagnostics.Inspect(request);
        Assert(report.Checks.Single(check=>check.Id == "offline-editing").State == EnvironmentCheckState.Good,"Offline editing was reported unavailable.");
        Assert(report.Checks.Single(check=>check.Id == "game").State == EnvironmentCheckState.Notice && report.Checks.Single(check=>check.Id == "converter").Remedy == "converter","Optional dependencies blocked normal offline use.");
        Assert(report.Checks.Where(check=>check.Id.EndsWith("-access")).All(check=>check.State == EnvironmentCheckState.Notice),"Missing directories were reported as existing or inaccessible.");
        Assert(!Directory.Exists(request.DataDirectory) && !Directory.Exists(request.SettingsDirectory) && Directory.GetFiles(root,"*",SearchOption.AllDirectories).SequenceEqual(before),"Diagnosis created user directories or retained write probes.");
        Assert(report.Checks.Select(check=>check.Id).Distinct().Count() == report.Checks.Count,"Report contains ambiguous duplicate checks.");
    }
    internal static void EnvironmentFailures(string root)
    {
        string obstruction = Path.Combine(root,"file-instead-of-directory"); File.WriteAllText(obstruction,"preserve");
        var request = Request(root) with { DataDirectory = Path.Combine(obstruction,"child"), SettingsDirectory = root,
            ConfiguredConverter = Path.Combine(root,"missing-ffmpeg.exe"), GameDirectory = Path.Combine(root,"moved-game") };
        var report = EnvironmentDiagnostics.Inspect(request);
        Assert(report.Checks.Single(check=>check.Id == "data-access").State == EnvironmentCheckState.Problem,"A blocked path was reported writable.");
        Assert(report.Checks.Single(check=>check.Id == "settings-access").State == EnvironmentCheckState.Good,"An existing writable directory failed diagnosis.");
        Assert(report.Checks.Single(check=>check.Id == "game").Remedy == "game" && report.Checks.Single(check=>check.Id == "converter").Detail.Contains("失效"),"Moved dependencies have no repair action.");
        Assert(File.ReadAllText(obstruction) == "preserve" && !Directory.EnumerateFiles(root,".nephren-access-*").Any(),"Directory checks changed existing files or left temporary files.");
        string outside = Path.Combine(root,"outside"); Directory.CreateDirectory(outside);
        string link = Path.Combine(root,"link"); bool created = false;
        try
        {
            try { Directory.CreateSymbolicLink(link,outside); created = true; }
            catch (UnauthorizedAccessException) { Console.WriteLine("INFO Diagnostic directory-link test skipped: privilege unavailable."); }
            if (created)
            {
                var linked = EnvironmentDiagnostics.Inspect(request with { DataDirectory = link });
                Assert(linked.Checks.Single(check=>check.Id == "data-access").State == EnvironmentCheckState.Problem && !Directory.EnumerateFiles(outside).Any(),"Write probe followed an external link.");
            }
        }
        finally { if (created) Directory.Delete(link); }
    }
    internal static void GameCapabilities(string root)
    {
        string steam = Path.Combine(root,"steamapps");
        string game = Path.Combine(steam,"common","Stronghold Crusader Definitive Edition");
        Directory.CreateDirectory(Path.GetDirectoryName(GameLibrary.ManagedAssembly(game))!);
        Directory.CreateDirectory(Path.GetDirectoryName(GameLibrary.NativeLibrary(game))!);
        File.WriteAllBytes(GameLibrary.ManagedAssembly(game),[1,2]);
        File.WriteAllBytes(GameLibrary.NativeLibrary(game),[3,4]);
        File.WriteAllText(Path.Combine(steam,"appmanifest_3024040.acf"),"\"AppState\" { \"buildid\" \"123456\" }");
        string converter = Path.Combine(root,"ffmpeg.exe"); File.WriteAllText(converter,"not executable: never launch during inspection");
        var request = Request(root) with { GameDirectory = game, Offline = false, ConverterPath = converter };
        var report = EnvironmentDiagnostics.Inspect(request);
        Assert(report.SteamBuild == "123456" && report.NativeTemplates.Contains("尚未适配"),"Game build or native compatibility is incorrect.");
        Assert(report.Checks.Single(check=>check.Id == "native-templates").State == EnvironmentCheckState.Notice && report.Checks.Single(check=>check.Id == "castle-templates").State == EnvironmentCheckState.Notice,"File presence incorrectly claimed verified compatibility.");
        var converterCheck=report.Checks.Single(check=>check.Id == "converter");
        Assert(converterCheck.State == EnvironmentCheckState.Notice && converterCheck.Remedy == "converter" && report.Paths["转码程序"] == converter,
            "Converter discovery lost its configured path or incorrectly claimed executable compatibility.");
        var offline = EnvironmentDiagnostics.Inspect(request with { Offline = true });
        Assert(offline.Checks.Single(check=>check.Id == "game").Detail.Contains("离线"),"Offline mode was silently overridden.");
    }
    internal static void Redaction(string root)
    {
        var redactor = new DiagnosticRedactor(new Dictionary<string,string> { ["作品目录"] = @"D:\Private\Alice\Projects" },"Alice","ALICE-PC");
        string text = "Alice ALICE-PC D:\\Private\\Alice\\Projects\\lord.json\nD:/Private/Alice/Projects/test\n\\\\server\\share\\private\n";
        string once = redactor.Redact(text);
        Assert(!once.Contains("Alice",StringComparison.OrdinalIgnoreCase) && !once.Contains("server") && !once.Contains("D:\\") && redactor.Redact(once) == once,"Redaction leaked identities/paths or was not repeatable.");
        string logs = Path.Combine(root,"logs"); Directory.CreateDirectory(logs);
        string log = Path.Combine(logs,"nephren-events.jsonl");
        var lines = Enumerable.Range(0,240).Select(index=>JsonSerializer.Serialize(new { utc = "2026-11-28T00:00:00Z",version = "preview.10", phase = "保存 "+@"D:\Other\Alice\secret.aivjson",elapsedMilliseconds = index,errorType = "System.IO.IOException",message = "PRIVATE_DOCUMENT_PAYLOAD",exception = "PRIVATE_STACK_PAYLOAD" })).ToArray();
        File.WriteAllLines(log,lines.Concat(new[]{"corrupt partial record"}));
        var report = EnvironmentDiagnostics.Inspect(Request(root));
        string preview = SupportDiagnostics.Preview("preview.10",report,logs,"实际失败：D:\\Other\\private",redactor);
        Assert(!preview.Contains("PRIVATE_DOCUMENT_PAYLOAD") && !preview.Contains("PRIVATE_STACK_PAYLOAD") && !preview.Contains("Alice") && !preview.Contains("D:\\\\Other"),"Diagnostic preview exposed raw logs or personal paths.");
        string json = preview[preview.IndexOf('{')..]; using var parsed = JsonDocument.Parse(json);
        Assert(parsed.RootElement.GetProperty("recentEvents").GetArrayLength() == 200 && parsed.RootElement.GetProperty("skippedLogRecords").GetInt32() == 1,"Log selection is unbounded or ignores malformed data.");
        Assert(parsed.RootElement.GetProperty("recentEvents")[0].GetProperty("elapsedMilliseconds").GetInt64() == 239,"Diagnostic summary omitted the newest event.");
        Assert(File.ReadAllLines(log).Length == 241,"Reading diagnostics changed the log.");
        Reject<InvalidDataException>(()=>SupportDiagnostics.Preview("v",report,logs,new string('x',16001),redactor));
        Reject<InvalidDataException>(()=>redactor.Redact(new string('x',2*1024*1024+1)));
    }
    internal static void Export(string root)
    {
        var redactor = new DiagnosticRedactor(new Dictionary<string,string>(),"SensitiveUser","SensitivePC");
        string path = Path.Combine(root,"report.zip");
        SupportDiagnostics.Export(path,"用户确认的说明 SensitiveUser\nD:\\secret\\file", "preview.10+commit",redactor);
        using (var archive = ZipFile.OpenRead(path))
        {
            Assert(archive.Entries.Select(entry=>entry.FullName).Order().SequenceEqual(new[]{"diagnostic-report.txt","manifest.json"}),"Diagnostic ZIP includes unexpected user files.");
            using var reader = new StreamReader(archive.GetEntry("diagnostic-report.txt")!.Open()); string report = reader.ReadToEnd();
            Assert(!report.Contains("SensitiveUser") && !report.Contains("D:\\") && report.Contains("用户确认"),"Export skipped final redaction or ignored reviewed text.");
            using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
            Assert(manifest.RootElement.GetProperty("reportSha256").GetString() == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(report))),"Diagnostic integrity metadata does not match the exported report.");
        }
        byte[] original = File.ReadAllBytes(path);
        using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            bool rejected = false;
            try { SupportDiagnostics.Export(path,"replacement","v",redactor); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { rejected = true; }
            Assert(rejected,"A locked diagnostic output was replaced.");
        }
        Assert(File.ReadAllBytes(path).SequenceEqual(original) && !Directory.EnumerateFiles(root,".nephren-*.tmp").Any(),"Failed export changed the existing report or retained temporary data.");
        Reject<InvalidDataException>(()=>SupportDiagnostics.Export(Path.Combine(root,"too-large.zip"),new string('x',2*1024*1024+1),"v",redactor));
    }
}
