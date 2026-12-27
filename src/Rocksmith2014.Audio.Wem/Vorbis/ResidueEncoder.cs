namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>Writes the coupled values of both channels (residue type 2, res0.c of libvorbis).</summary>
internal sealed class ResidueEncoder(ResidueSetup setup, Codebook[] books)
{
    private const int Channels = 2;
    private const int Stages = 8;

    // A partition gets the first class whose limits it stays within; the last class has none.
    private static readonly int[] MagnitudeLimits = [0, 1, 1, 2, 2, 4, 8, 16, 32];
    private static readonly int[] AngleLimits = [0, 0, 999, 0, 999, 4, 8, 16, 32];

    private readonly int[] _values = new int[setup.End - setup.Begin];
    private readonly int[] _classes = new int[(setup.End - setup.Begin) / setup.PartitionSize];

    public void Write(BitWriter writer, int[] magnitudes, int[] angles)
    {
        for (int i = 0; i < _values.Length; i += Channels)
        {
            int bin = (setup.Begin + i) / Channels;
            _values[i] = magnitudes[bin];
            _values[i + 1] = angles[bin];
        }

        int size = setup.PartitionSize;
        for (int p = 0; p < _classes.Length; p++)
            _classes[p] = Classify(_values.AsSpan(p * size, size));

        Codebook classBook = books[setup.ClassBook];
        int perWord = classBook.Dimensions;
        for (int stage = 0; stage < Stages; stage++)
        {
            for (int first = 0; first < _classes.Length; first += perWord)
            {
                if (stage == 0)
                    classBook.Encode(writer, ClassWord(first, perWord));

                for (int p = first; p < Math.Min(first + perWord, _classes.Length); p++)
                {
                    int book = setup.StageBooks[_classes[p]][stage];
                    if (book >= 0)
                        WritePartition(writer, books[book], _values.AsSpan(p * size, size));
                }
            }
        }
    }

    private int ClassWord(int first, int count)
    {
        int word = 0;
        for (int p = first; p < first + count; p++)
            word = word * setup.StageBooks.Length + (p < _classes.Length ? _classes[p] : 0);

        return word;
    }

    private static void WritePartition(BitWriter writer, Codebook book, Span<int> values)
    {
        for (int i = 0; i < values.Length; i += book.Dimensions)
            book.Encode(writer, book.EncodeVector(values.Slice(i, book.Dimensions)));
    }

    private static int Classify(ReadOnlySpan<int> values)
    {
        int magnitude = 0;
        int angle = 0;
        for (int i = 0; i < values.Length; i += Channels)
        {
            magnitude = Math.Max(magnitude, Math.Abs(values[i]));
            angle = Math.Max(angle, Math.Abs(values[i + 1]));
        }

        int result = 0;
        while (result < MagnitudeLimits.Length && (magnitude > MagnitudeLimits[result] || angle > AngleLimits[result]))
            result++;

        return result;
    }
}
