using System.Buffers.Binary;

namespace Nephren.Core;

public enum WaveStatus { Invalid, Unverified, Standard }
public sealed record WaveInspection(WaveStatus Status, string Description, int Format = 0, int Channels = 0, int SampleRate = 0, int Bits = 0)
{
    public static WaveInspection Inspect(ReadOnlySpan<byte> bytes)
    {
        static WaveInspection Invalid(string detail) => new(WaveStatus.Invalid, "WAV 结构损坏：" + detail);
        if (bytes.Length < 44 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
            return Invalid("需要 RIFF/WAVE 文件头。");
        long end = (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) + 8;
        if (end != bytes.Length) return Invalid("RIFF 长度与文件长度不一致。");
        ReadOnlySpan<byte> format = default;
        uint dataSize = 0;
        bool dataFound = false;
        int offset = 12;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 8) return Invalid("数据块头不完整。");
            var chunk = bytes[offset..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long next = (long)offset + 8 + size + (size & 1);
            if (next > bytes.Length) return Invalid("数据块长度或填充越界。");
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                if (!format.IsEmpty || size < 16) return Invalid("格式块缺失字段或重复。");
                format = chunk.Slice(8, (int)size);
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                if (dataFound || size == 0) return Invalid("音频数据为空或有重复数据块。");
                dataFound = true;
                dataSize = size;
            }
            offset = (int)next;
        }
        if (format.IsEmpty || !dataFound) return Invalid("缺少格式块或音频数据。");
        int tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        uint rate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
        uint byteRate = BinaryPrimitives.ReadUInt32LittleEndian(format[8..]);
        int align = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        if (channels == 0 || rate == 0 || rate > int.MaxValue || byteRate == 0 || align == 0)
            return Invalid("声道、采样率、字节率或块对齐无效。");
        if (format.Length != 16 && (format.Length < 18 || BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) > format.Length - 18))
            return Invalid("扩展格式长度无效。");
        bool pcm = tag == 1, floating = tag == 3;
        if (tag == 0xFFFE)
        {
            if (format.Length < 40 || BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) < 22)
                return Invalid("扩展 WAV 格式信息不完整。");
            var subtype = new Guid(format.Slice(24, 16));
            pcm = subtype == new Guid("00000001-0000-0010-8000-00aa00389b71");
            floating = subtype == new Guid("00000003-0000-0010-8000-00aa00389b71");
            int validBits = BinaryPrimitives.ReadUInt16LittleEndian(format[18..]);
            if ((pcm || floating) && (validBits == 0 || validBits > bits)) return Invalid("有效位深超出容器位深。");
        }
        if (pcm || floating)
        {
            if ((pcm && bits is not (8 or 16 or 24 or 32)) || (floating && bits is not (32 or 64)) ||
                align != (long)channels * bits / 8 || byteRate != (long)rate * align || dataSize % align != 0)
                return Invalid("位深、块对齐、字节率或数据长度不一致。");
        }
        bool standard = tag == 1 && channels == 1 && rate == 44100 && bits == 16;
        return new(standard ? WaveStatus.Standard : WaveStatus.Unverified,
            standard ? "44.1 kHz · 16 位 · 单声道 PCM" : $"未验证格式：编码 {tag} · {rate} Hz · {bits} 位 · {channels} 声道；输出前需规范化。",
            tag, channels, (int)rate, bits);
    }
}
