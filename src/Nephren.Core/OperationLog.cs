using System.Text;
using System.Text.Json;

namespace Nephren.Core;

/// <summary>Best-effort local diagnostics. Contains operation metadata, never document/media payloads.</summary>
public sealed class OperationLog(string directory, string version, int maxBytes = 2 * 1024 * 1024, int retainedFiles = 5)
{
    private readonly object gate = new();
    private string? current;
    public string DirectoryPath { get; } = Path.GetFullPath(directory);

    public bool Write(string operationId, string phase, long elapsedMilliseconds = 0, Exception? error = null)
    {
        try
        {
            string? Limit(string? value) => value is { Length: > 16000 } ? value[..16000] : value;
            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                utc = DateTime.UtcNow, version, operationId, phase, elapsedMilliseconds,
                errorType = error?.GetType().FullName, errorCode = error?.HResult, message = Limit(error?.Message), exception = Limit(error?.ToString())
            }) + "\n");
            if (line.Length > maxBytes) return false;
            lock (gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                if (current is null || File.Exists(current) && new FileInfo(current).Length + line.Length > maxBytes)
                    current = Path.Combine(DirectoryPath, $"nephren-{DateTime.UtcNow:yyyyMMdd-HHmmssfffffff}-{Guid.NewGuid():N}.jsonl");
                using (var stream = new FileStream(current, FileMode.Append, FileAccess.Write, FileShare.Read)) stream.Write(line);
                int kept = 1;
                foreach (var file in new DirectoryInfo(DirectoryPath).EnumerateFiles("nephren-*.jsonl").OrderByDescending(file => file.LastWriteTimeUtc))
                {
                    if (file.FullName == current) continue;
                    if (++kept <= retainedFiles) continue;
                    try
                    {
                        using (new FileStream(file.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                        file.Delete();
                    }
                    catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { }
                }
            }
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }
}
