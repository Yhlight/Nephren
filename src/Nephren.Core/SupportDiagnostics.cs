using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nephren.Core;

public sealed class DiagnosticRedactor
{
    private readonly KeyValuePair<string,string>[] roots;
    private readonly string[] identities;
    public DiagnosticRedactor(IReadOnlyDictionary<string,string> paths, string? user = null, string? machine = null)
    {
        roots = paths.Where(pair => !string.IsNullOrWhiteSpace(pair.Value) && pair.Value.Length > 3)
            .OrderByDescending(pair => pair.Value.Length).ToArray();
        identities = new[] { user,machine }.OfType<string>().Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public string Redact(string text)
    {
        if (text.Length > 2*1024*1024) throw new InvalidDataException("待脱敏的文本过长，请减少报告内容。");
        try { return RedactCore(text); }
        catch (RegexMatchTimeoutException error) { throw new InvalidDataException("文本脱敏超时，请减少报告内容后重试。",error); }
    }
    private string RedactCore(string text)
    {
        foreach (var pair in roots)
        {
            string token = "[" + pair.Key + "]";
            text = text.Replace(pair.Value,token,StringComparison.OrdinalIgnoreCase)
                .Replace(pair.Value.Replace('\\','/'),token,StringComparison.OrdinalIgnoreCase);
        }
        text = Regex.Replace(text,@"(?i)(?<![\p{L}\p{N}])(?:[A-Z]:[\\/]|\\\\)[^\r\n\t<>""|]*","[路径]",RegexOptions.None,TimeSpan.FromSeconds(2));
        foreach (string identity in identities)
            text = Regex.Replace(text,@"(?<![\p{L}\p{N}_\[])" + Regex.Escape(identity) + @"(?![\p{L}\p{N}_\]])","[身份]",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
        return text;
    }
}

public static class SupportDiagnostics
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Preview(string version, EnvironmentReport environment, string? logDirectory, string reproduction, DiagnosticRedactor redactor)
    {
        if (reproduction.Length > 16000) throw new InvalidDataException("复现说明请控制在 16000 字以内。");
        var events = new List<object>();
        int skipped = 0;
        if (logDirectory is not null && Directory.Exists(logDirectory))
        {
            try
            {
                WorkspaceStorageService.CheckNoLinks(logDirectory);
                foreach (var file in new DirectoryInfo(logDirectory).EnumerateFiles("nephren-*.jsonl").OrderByDescending(file => file.LastWriteTimeUtc).Take(5))
                {
                    try
                    {
                        WorkspaceStorageService.CheckNoLinks(file.FullName);
                        if (file.Length > 2*1024*1024) { skipped++; continue; }
                        using var stream = new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        // Bound reads even if a writer appends while the report is assembled.
                        byte[] bytes = new byte[Math.Min(stream.Length,2*1024*1024)];
                        int count = 0, read;
                        while (count < bytes.Length && (read = stream.Read(bytes,count,bytes.Length-count)) > 0) count += read;
                        var recent = new Queue<object>();
                        foreach (string line in Encoding.UTF8.GetString(bytes,0,count).Split('\n'))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                using var json = JsonDocument.Parse(line);
                                var item = json.RootElement;
                                string? Field(string name) => item.TryGetProperty(name,out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                                string Limit(string? value) => value is null ? "" : value[..Math.Min(value.Length,300)];
                                recent.Enqueue(new { utc = Limit(Field("utc")), version = Limit(Field("version")), phase = Limit(Field("phase")),
                                    elapsedMilliseconds = item.TryGetProperty("elapsedMilliseconds",out var elapsed) && elapsed.TryGetInt64(out long number) ? number : 0,
                                    errorType = Limit(Field("errorType")), errorCode = item.TryGetProperty("errorCode",out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int errorCode) ? (int?)errorCode : null });
                                if (recent.Count > 200) recent.Dequeue();
                            }
                            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { skipped++; }
                        }
                        events.AddRange(recent.Reverse());
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { skipped++; }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { skipped++; }
        }
        string jsonText = JsonSerializer.Serialize(new { schemaVersion = 1, product = "Nephren", version, environment, reproduction,
            recentEvents = events.Take(200), skippedLogRecords = skipped },Pretty);
        return "Nephren 诊断报告\n\n目录和设备身份已替换。日志仅保留时间、版本、阶段、耗时、异常类型与错误码。\n请检查复现说明及预览内容，导出后自行选择反馈方式。\n\n" + redactor.Redact(jsonText);
    }
    public static void Export(string path, string reviewedText, string version, DiagnosticRedactor redactor)
    {
        if (Encoding.UTF8.GetByteCount(reviewedText) > 2*1024*1024) throw new InvalidDataException("诊断报告超过 2 MiB，请减少说明或日志内容。");
        string text = redactor.Redact(reviewedText);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > 2*1024*1024) throw new InvalidDataException("脱敏后的诊断报告超过 2 MiB，请减少内容。");
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory,ZipArchiveMode.Create,true))
        {
            using (var report = archive.CreateEntry("diagnostic-report.txt").Open()) report.Write(bytes);
            using var manifest = new StreamWriter(archive.CreateEntry("manifest.json").Open(),new UTF8Encoding(false));
            manifest.Write(JsonSerializer.Serialize(new { schemaVersion = 1, product = "Nephren", version, createdUtc = DateTime.UtcNow,
                reportSha256 = Convert.ToHexString(SHA256.HashData(bytes)), redacted = true },Pretty));
        }
        AtomicFile.WriteBytes(path,memory.ToArray(),overwrite:true);
    }
}
