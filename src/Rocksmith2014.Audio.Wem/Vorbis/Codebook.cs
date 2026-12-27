using System.Numerics;

namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>One Vorbis codebook: a Huffman code per entry and, for residue books, a small vector per entry.</summary>
internal sealed class Codebook
{
    private const int MaxLength = 32;

    private readonly byte[] _lengths;
    private readonly uint[] _codes;
    private readonly int[] _quantList;
    private readonly int _minimum;
    private readonly int _delta;

    /// <summary>Values each dimension of a vector can take.</summary>
    private readonly int _steps;

    public int Dimensions { get; }

    public int Entries => _lengths.Length;

    /// <summary>Reads a codebook in the packed form of the Wwise library.</summary>
    public Codebook(BitReader reader)
    {
        Dimensions = (int)reader.Read(4);
        _lengths = new byte[reader.Read(14)];
        ReadLengths(reader);
        _codes = BuildCodes(_lengths);

        _quantList = [];
        if (reader.Read(1) == 0)
            return;

        _minimum = (int)UnpackFloat(reader.Read(32));
        _delta = (int)UnpackFloat(reader.Read(32));
        int valueBits = (int)reader.Read(4) + 1;
        reader.Read(1); // each value adds to the last one; not used by any book of the encoder
        _steps = StepsPerDimension(Entries, Dimensions);
        _quantList = new int[_steps];
        for (int i = 0; i < _steps; i++)
            _quantList[i] = (int)reader.Read(valueBits);
    }

    public void Encode(BitWriter writer, int entry)
    {
        if (_lengths[entry] == 0)
            throw new InvalidOperationException("The codebook entry has no code.");

        writer.Write(_codes[entry], _lengths[entry]);
    }

    /// <summary>Reads one entry number.</summary>
    public int Decode(BitReader reader)
    {
        uint code = 0;
        for (int length = 1; length <= MaxLength; length++)
        {
            code |= reader.Read(1) << (length - 1);
            for (int entry = 0; entry < Entries; entry++)
            {
                if (_lengths[entry] == length && _codes[entry] == code)
                    return entry;
            }
        }

        throw new InvalidDataException("Unknown code word.");
    }

    /// <summary>The value of an entry's vector in one dimension.</summary>
    public int ValueAt(int entry, int dimension)
    {
        for (int i = 0; i < dimension; i++)
            entry /= _steps;

        return _quantList[entry % _steps] * _delta + _minimum;
    }

    /// <summary>Finds the entry closest to the values and subtracts its vector from them.</summary>
    public int EncodeVector(Span<int> values)
    {
        // The quantized values are stored as middle, middle - 1, middle + 1, middle - 2 ..., so the entry can be calculated.
        int middle = _steps >> 1;
        int entry = 0;
        Span<int> chosen = stackalloc int[Dimensions];
        for (int i = Dimensions - 1; i >= 0; i--)
        {
            int step = (values[i] - _minimum + (_delta >> 1)) / _delta;
            int index = step < middle ? ((middle - step) << 1) - 1 : (step - middle) << 1;
            entry = entry * _steps + Math.Clamp(index, 0, _steps - 1);
            chosen[i] = step * _delta + _minimum;
        }

        if (_lengths[entry] == 0)
        {
            entry = FindNearest(values);
            for (int i = 0; i < Dimensions; i++)
                chosen[i] = ValueAt(entry, i);
        }

        for (int i = 0; i < Dimensions; i++)
            values[i] -= chosen[i];

        return entry;
    }

    private int FindNearest(ReadOnlySpan<int> values)
    {
        int best = -1;
        int bestError = int.MaxValue;
        for (int entry = 0; entry < Entries; entry++)
        {
            if (_lengths[entry] == 0)
                continue;

            int error = 0;
            for (int i = 0, rest = entry; i < Dimensions; i++, rest /= _steps)
            {
                int difference = _quantList[rest % _steps] * _delta + _minimum - values[i];
                error += difference * difference;
            }

            if (error < bestError)
            {
                bestError = error;
                best = entry;
            }
        }

        return best;
    }

    private void ReadLengths(BitReader reader)
    {
        if (reader.Read(1) == 1)
        {
            int length = (int)reader.Read(5) + 1;
            for (int entry = 0; entry < Entries; length++)
            {
                int count = (int)reader.Read(BitCount(Entries - entry));
                _lengths.AsSpan(entry, count).Fill((byte)length);
                entry += count;
            }

            return;
        }

        int lengthBits = (int)reader.Read(3);
        bool sparse = reader.Read(1) == 1;
        for (int entry = 0; entry < Entries; entry++)
        {
            if (!sparse || reader.Read(1) == 1)
                _lengths[entry] = (byte)(reader.Read(lengthBits) + 1);
        }
    }

    /// <summary>Gives each entry the lowest free code of its length, as the Vorbis specification says.</summary>
    private static uint[] BuildCodes(byte[] lengths)
    {
        var codes = new uint[lengths.Length];
        var next = new ulong[MaxLength + 1];
        for (int entry = 0; entry < lengths.Length; entry++)
        {
            int length = lengths[entry];
            if (length == 0)
                continue;

            ulong code = next[length];
            for (int i = 0; i < length; i++)
                codes[entry] |= (uint)((code >> i) & 1) << (length - 1 - i);

            for (int i = length; i > 0; i--)
            {
                if ((next[i] & 1) != 0)
                {
                    next[i] = i == 1 ? next[1] + 1 : next[i - 1] << 1;
                    break;
                }

                next[i]++;
            }

            for (int i = length + 1; i <= MaxLength && next[i] >> 1 == code; i++)
            {
                code = next[i];
                next[i] = next[i - 1] << 1;
            }
        }

        return codes;
    }

    /// <summary>The largest whole number whose power of <paramref name="dimensions"/> is not above the entry count.</summary>
    private static int StepsPerDimension(int entries, int dimensions)
    {
        int steps = 1;
        while (BigInteger.Pow(steps + 1, dimensions) <= entries)
            steps++;

        return steps;
    }

    private static double UnpackFloat(uint bits)
    {
        double mantissa = bits & 0x1FFFFF;
        int exponent = (int)((bits >> 21) & 0x3FF) - 788;
        return Math.ScaleB((bits >> 31) != 0 ? -mantissa : mantissa, exponent);
    }

    /// <summary>Number of bits the value needs.</summary>
    internal static int BitCount(int value) => 32 - BitOperations.LeadingZeroCount((uint)value);
}

/// <summary>The codebooks a Wwise runtime knows. A wem file names them by number only.</summary>
internal static class CodebookLibrary
{
    private static readonly byte[] Data = Resources.Read("Codebooks.bin");

    public static Codebook Load(int id)
    {
        int offsets = BitConverter.ToInt32(Data, Data.Length - 4);
        return new Codebook(new BitReader(Data, BitConverter.ToInt32(Data, offsets + 4 * id)));
    }
}
