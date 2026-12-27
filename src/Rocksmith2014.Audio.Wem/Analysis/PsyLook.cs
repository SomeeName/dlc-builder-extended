namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>Psychoacoustic settings for one kind of block.</summary>
internal sealed class PsyLook
{
    /// <summary>Tone curves: 17 half octaves, 8 levels each, 2 limits and 56 values.</summary>
    private const int ToneBands = 17;
    private const int ToneLevels = 8;
    private const int ToneCurveSize = 58;

    private static readonly PsyLook[] Looks = [.. Enum.GetValues<BlockKind>().Select(kind => new PsyLook(kind))];

    public static PsyLook For(BlockKind kind) => Looks[(int)kind];

    /// <summary>Number of frequency bins.</summary>
    public int Bins { get; }

    /// <summary>Threshold of hearing per bin.</summary>
    public float[] Ath { get; }

    /// <summary>Position of each bin on the logarithmic frequency scale.</summary>
    public int[] Octave { get; }

    public int FirstOctave { get; }

    public int OctaveLines { get; }

    /// <summary>First and last bin (upper and lower 16 bits) of the range the noise around each bin is averaged over.</summary>
    public int[] Bark { get; }

    /// <summary>Upper limit for the width of the noise range.</summary>
    public int NoiseWindow { get; }

    public float[] NoiseCompand { get; }

    public float[] NoiseOffset { get; }

    /// <summary>How far the noise curve may be lowered around a peak.</summary>
    public float[] PeakCap { get; }

    private readonly float[] _toneCurves;

    private PsyLook(BlockKind kind)
    {
        bool isLong = kind >= BlockKind.Transition;
        string size = isLong ? "Long" : "Short";
        Bins = isLong ? Block.LongSize / 2 : Block.ShortSize / 2;
        FirstOctave = isLong ? -226 : -34;
        OctaveLines = isLong ? 776 : 585;
        NoiseWindow = isLong ? 100 : 15;
        Ath = EncoderTables.Floats(size + "Ath");
        Octave = EncoderTables.Ints(size + "Octave");
        Bark = EncoderTables.Ints(size + "Bark");
        NoiseCompand = EncoderTables.Floats(size + "NoiseCompand");
        NoiseOffset = EncoderTables.Floats($"{size}NoiseOffset{(int)kind & 1}");
        PeakCap = EncoderTables.Floats(size + "PeakCap");
        _toneCurves = EncoderTables.Floats(size + "ToneCurves");
    }

    public ReadOnlySpan<float> ToneCurve(int band, int level) =>
        _toneCurves.AsSpan((Math.Clamp(band, 0, ToneBands - 1) * ToneLevels + Math.Clamp(level, 0, ToneLevels - 1)) * ToneCurveSize, ToneCurveSize);
}
