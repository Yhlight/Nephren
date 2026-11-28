namespace Nephren.Core;

// Managed adaptation of Mark Adler's blast decoder. See THIRD-PARTY-NOTICES.md.
internal static class ImplodeDecoder
{
    private static readonly CodeTable Literals = new(
    [
        11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8, 9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12,
        11, 7, 9, 11, 12, 6, 7, 22, 5, 7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12, 8, 12, 5,
        38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27, 44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12,
        45, 12, 61, 12, 45, 44, 173
    ]);
    private static readonly CodeTable Lengths = new([2, 35, 36, 53, 38, 23]);
    private static readonly CodeTable Distances = new([2, 20, 53, 230, 247, 151, 248]);
    private static readonly int[] BaseLengths = [3, 2, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264];

    public static byte[] Decode(ReadOnlySpan<byte> source, int size)
    {
        var reader = new BitReader(source);
        int literalEncoding = reader.Read(8);
        int dictionaryBits = reader.Read(8);
        if (literalEncoding is not (0 or 1) || dictionaryBits is < 4 or > 6)
            throw new InvalidDataException("旧版城堡的 PKWARE 数据头无效。");

        var output = new byte[size];
        int cursor = 0;
        while (true)
        {
            if (reader.Read(1) == 0)
            {
                if (cursor >= output.Length)
                    throw new InvalidDataException("旧版城堡压缩数据超出声明长度。");
                output[cursor++] = (byte)(literalEncoding == 0 ? reader.Read(8) : Literals.Read(ref reader));
                continue;
            }

            int symbol = Lengths.Read(ref reader);
            int length = BaseLengths[symbol] + reader.Read(Math.Max(0, symbol - 7));
            if (length == 519)
                break;
            int bits = length == 2 ? 2 : dictionaryBits;
            int distance = (Distances.Read(ref reader) << bits) + reader.Read(bits) + 1;
            if (distance > cursor || length > size - cursor)
                throw new InvalidDataException("旧版城堡压缩数据的引用越界。");
            for (int index = 0; index < length; index++, cursor++)
                output[cursor] = output[cursor - distance];
        }
        if (cursor != size)
            throw new InvalidDataException("旧版城堡解压长度与数据段不一致。");
        return output;
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> source;
        private int cursor;
        private int buffer;
        private int buffered;

        public BitReader(ReadOnlySpan<byte> source) => this.source = source;

        public int Read(int bits)
        {
            while (buffered < bits)
            {
                if (cursor == source.Length)
                    throw new InvalidDataException("旧版城堡压缩数据被截断。");
                buffer |= source[cursor++] << buffered;
                buffered += 8;
            }
            int value = buffer & ((1 << bits) - 1);
            buffer >>= bits;
            buffered -= bits;
            return value;
        }
    }

    private sealed class CodeTable
    {
        private const int MaxBits = 13;
        private readonly int[] counts = new int[MaxBits + 1];
        private readonly int[] symbols;

        public CodeTable(byte[] encoding)
        {
            var lengths = new List<int>();
            foreach (byte run in encoding)
            {
                int length = run & 15, count = (run >> 4) + 1;
                counts[length] += count;
                lengths.AddRange(Enumerable.Repeat(length, count));
            }
            symbols = lengths.Select((length, symbol) => (length, symbol)).OrderBy(value => value.length).Select(value => value.symbol).ToArray();
        }

        public int Read(ref BitReader reader)
        {
            int value = 0, first = 0, index = counts[0];
            for (int length = 1; length <= MaxBits; length++)
            {
                value = (value << 1) | (reader.Read(1) ^ 1);
                int count = counts[length];
                if (value >= first && value - first < count)
                    return symbols[index + value - first];
                index += count;
                first = (first + count) << 1;
            }
            throw new InvalidDataException("旧版城堡的 PKWARE 编码无效。");
        }
    }
}
