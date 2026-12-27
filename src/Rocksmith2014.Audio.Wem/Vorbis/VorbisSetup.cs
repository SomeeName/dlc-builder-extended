namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>Layout of a floor curve: where its posts are and which codebooks write them.</summary>
internal sealed class FloorSetup
{
    public required int[] PartitionClasses { get; init; }
    public required int[] ClassDimensions { get; init; }
    public required int[] ClassSubclassBits { get; init; }
    public required int[] ClassMasterBooks { get; init; }
    public required int[][] SubclassBooks { get; init; }
    public required int Multiplier { get; init; }

    /// <summary>Post positions in stream order. The first two are the ends of the curve.</summary>
    public required int[] Posts { get; init; }
}

/// <summary>How the residue is cut into partitions and which codebooks write them.</summary>
internal sealed record ResidueSetup(int Begin, int End, int PartitionSize, int ClassBook, int[][] StageBooks);

/// <summary>The stream layout Wwise uses for Rocksmith: 48 kHz stereo, blocks of 256 and 2048 samples.</summary>
internal sealed class VorbisSetup
{
    public static readonly VorbisSetup Stereo48 = new(Resources.Read("Setup.bin"));

    public byte[] Packet { get; }

    public Codebook[] Books { get; }

    /// <summary>Floor and residue of the short block (0) and the long block (1).</summary>
    public FloorSetup[] Floors { get; } = new FloorSetup[2];

    public ResidueSetup[] Residues { get; } = new ResidueSetup[2];

    private VorbisSetup(byte[] packet)
    {
        Packet = packet;
        var reader = new BitReader(packet);
        Books = new Codebook[reader.Read(8) + 1];
        for (int i = 0; i < Books.Length; i++)
            Books[i] = CodebookLibrary.Load((int)reader.Read(10));

        var floors = ReadList(reader, ReadFloor);
        var residues = ReadList(reader, ReadResidue);
        var mappings = ReadList(reader, ReadMapping);
        foreach ((int block, int mapping) in ReadList(reader, r => ((int)r.Read(1), (int)r.Read(8))))
        {
            Floors[block] = floors[mappings[mapping].Floor];
            Residues[block] = residues[mappings[mapping].Residue];
        }
    }

    private static T[] ReadList<T>(BitReader reader, Func<BitReader, T> readItem)
    {
        var items = new T[reader.Read(6) + 1];
        for (int i = 0; i < items.Length; i++)
            items[i] = readItem(reader);

        return items;
    }

    private static FloorSetup ReadFloor(BitReader reader)
    {
        var partitions = new int[reader.Read(5)];
        for (int i = 0; i < partitions.Length; i++)
            partitions[i] = (int)reader.Read(4);

        int classes = partitions.Max() + 1;
        var dimensions = new int[classes];
        var subclassBits = new int[classes];
        var masterBooks = new int[classes];
        var subclassBooks = new int[classes][];
        for (int i = 0; i < classes; i++)
        {
            dimensions[i] = (int)reader.Read(3) + 1;
            subclassBits[i] = (int)reader.Read(2);
            masterBooks[i] = subclassBits[i] > 0 ? (int)reader.Read(8) : -1;
            subclassBooks[i] = new int[1 << subclassBits[i]];
            for (int k = 0; k < subclassBooks[i].Length; k++)
                subclassBooks[i][k] = (int)reader.Read(8) - 1;
        }

        int multiplier = (int)reader.Read(2) + 1;
        int rangeBits = (int)reader.Read(4);
        List<int> posts = [0, 1 << rangeBits];
        foreach (int partition in partitions)
        {
            for (int k = 0; k < dimensions[partition]; k++)
                posts.Add((int)reader.Read(rangeBits));
        }

        return new FloorSetup
        {
            PartitionClasses = partitions,
            ClassDimensions = dimensions,
            ClassSubclassBits = subclassBits,
            ClassMasterBooks = masterBooks,
            SubclassBooks = subclassBooks,
            Multiplier = multiplier,
            Posts = [.. posts],
        };
    }

    private static ResidueSetup ReadResidue(BitReader reader)
    {
        if (reader.Read(2) != 2)
            throw new InvalidDataException("Only residue type 2 is supported.");

        int begin = (int)reader.Read(24);
        int end = (int)reader.Read(24);
        int partitionSize = (int)reader.Read(24) + 1;
        var stages = new uint[reader.Read(6) + 1];
        int classBook = (int)reader.Read(8);
        for (int i = 0; i < stages.Length; i++)
        {
            stages[i] = reader.Read(3);
            if (reader.Read(1) == 1)
                stages[i] |= reader.Read(5) << 3;
        }

        var books = new int[stages.Length][];
        for (int i = 0; i < stages.Length; i++)
        {
            books[i] = new int[8];
            for (int stage = 0; stage < 8; stage++)
                books[i][stage] = (stages[i] >> stage & 1) == 1 ? (int)reader.Read(8) : -1;
        }

        return new ResidueSetup(begin, end, partitionSize, classBook, books);
    }

    private static (int Floor, int Residue) ReadMapping(BitReader reader)
    {
        bool hasSubmaps = reader.Read(1) == 1;
        bool hasCoupling = reader.Read(1) == 1;
        if (hasSubmaps || !hasCoupling || reader.Read(8) != 0)
            throw new InvalidDataException("Only one coupled channel pair is supported.");

        reader.Read(2); // the two channels of the pair, one bit each
        reader.Read(2); // reserved
        reader.Read(8); // time configuration, not used
        return ((int)reader.Read(8), (int)reader.Read(8));
    }
}
