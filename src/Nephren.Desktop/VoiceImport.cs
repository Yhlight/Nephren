using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Nephren.Core;

namespace Nephren.Desktop;

internal static class VoiceImport
{
    internal const string AudioFilter = "音频文件|*.wav;*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.flac;*.wma|WAV 文件|*.wav";
    internal const string WaveFilter = "WAV 文件|*.wav";

    internal static async Task AssignAsync(LordDeployment deployment, string lord, string slot, string input, bool overwrite,
        string? converterPath = null)
    {
        byte[] bytes = await ReadNormalizedAsync(input, converterPath);
        string temporary = Path.Combine(Path.GetTempPath(), $"nephren-import-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes);
            await Task.Run(() => deployment.AssignMedia(lord, slot, temporary, overwrite));
        }
        finally { File.Delete(temporary); }
    }

    internal static async Task<byte[]> ReadNormalizedAsync(string input, string? converterPath = null)
    {
        if (Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = await Task.Run(() => ReadLimited(input));
            var inspection = WaveInspection.Inspect(bytes);
            if (inspection.Status == WaveStatus.Invalid) throw new InvalidDataException(inspection.Description);
            if (inspection.Status == WaveStatus.Standard) return bytes;
        }

        string ffmpeg = FindFfmpeg(converterPath) ?? throw new InvalidDataException("转换此格式需要 FFmpeg。可在「设置」中选择 ffmpeg.exe，或直接导入 WAV。");
        string output = Path.Combine(Path.GetTempPath(), $"nephren-voice-{Guid.NewGuid():N}.wav");
        try
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-protocol_whitelist", "file",
                "-i", Path.GetFullPath(input), "-map", "0:a:0", "-map_metadata", "-1", "-ac", "1", "-ar", "44100", "-c:a", "pcm_s16le",
                "-fs", CustomLordMedia.MaxAssetBytes.ToString(CultureInfo.InvariantCulture), output })
                start.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = start };
            try
            {
                if (!process.Start())
                    throw new IOException("无法启动 FFmpeg。");
            }
            catch (Win32Exception error)
            {
                throw new IOException("无法启动 FFmpeg。请选择完整解压目录中的 ffmpeg.exe，或直接导入 WAV。", error);
            }
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync();
                await errors;
                throw new IOException("转换语音超时。请选择较短的录音，或直接导入 WAV。");
            }

            string log = (await errors).Trim();
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidDataException($"无法把音频转换成 WAV。{log[..Math.Min(log.Length, 400)]}");
            if (new FileInfo(output).Length >= CustomLordMedia.MaxAssetBytes)
                throw new InvalidDataException("转换后的 WAV 达到 128 MB 上限。请缩短音频后再导入。");
            byte[] bytes = await Task.Run(() => ReadLimited(output));
            if (WaveInspection.Inspect(bytes).Status != WaveStatus.Standard)
                throw new InvalidDataException("转码结果不符合 44.1 kHz、16 位、单声道 PCM 格式。");
            return bytes;
        }
        finally
        {
            File.Delete(output);
        }
    }

    private static byte[] ReadLimited(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > CustomLordMedia.MaxAssetBytes) throw new InvalidDataException("音频文件超过 128 MiB。");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static bool IsFfmpegPath(string path) => Path.IsPathFullyQualified(path) &&
        Path.GetFileName(path).Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    internal static string? FindFfmpeg(string? preferred)
    {
        if (preferred is not null)
            return IsFfmpegPath(preferred) ? preferred : null;
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string directory = Environment.ExpandEnvironmentVariables(entry.Trim('"'));
            if (!Path.IsPathFullyQualified(directory))
                continue;
            string executable = Path.Combine(directory, "ffmpeg.exe");
            if (File.Exists(executable))
                return executable;
        }
        return null;
    }
}
