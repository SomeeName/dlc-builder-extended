namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>Mixes a sound with any number of speakers down to left and right with the factors of Wwise.</summary>
internal sealed class StereoMixer
{
    public const int MostChannels = 8;

    // Bits of the channel mask in wave files. The channels are in the order of these bits.
    private const uint FrontLeft = 0x1;
    private const uint FrontRight = 0x2;
    private const uint FrontCenter = 0x4;
    private const uint BackLeft = 0x10;
    private const uint BackRight = 0x20;
    private const uint FrontLeftOfCenter = 0x40;
    private const uint FrontRightOfCenter = 0x80;
    private const uint SideLeft = 0x200;
    private const uint SideRight = 0x400;

    /// <summary>Factor of a sound that comes from the middle or from behind (-3 dB).</summary>
    private const float Reduced = 0.70710678f;

    /// <summary>The masks Wwise assumes for 3 to 8 channels if the file has none.</summary>
    private static readonly uint[] DefaultMasks = [0xB, 0x33, 0x37, 0x3F, 0x637, 0x63F];

    private readonly float[] _left;
    private readonly float[] _right;

    public StereoMixer(int channels, uint mask)
    {
        (_left, _right) = channels switch
        {
            1 => ([Reduced], [Reduced]),
            2 => ([1f, 0f], [0f, 1f]),
            _ => GetFactors(channels, mask),
        };

        // Both sides have the same sum, except in files with an unusual set of speakers. It is added up in floats
        // (Sum would use doubles), which changes the last bit.
        float sum = 0;
        foreach (float factor in _left)
            sum += factor;

        Reduction = Math.Max(sum, 1f);
        float scale = 1f / Reduction;
        for (int i = 0; i < channels; i++)
        {
            _left[i] *= scale;
            _right[i] *= scale;
        }
    }

    /// <summary>What the sum was divided by so that it does not become too loud.</summary>
    public float Reduction { get; }

    /// <summary>Removes the constant part of each channel and mixes them.</summary>
    public float[][] Mix(ReadOnlySpan<float> interleaved, int sampleRate)
    {
        int channels = _left.Length;
        int frames = interleaved.Length / channels;
        float[][] result = [new float[frames], new float[frames]];
        var source = new float[frames];
        for (int channel = 0; channel < channels; channel++)
        {
            if (_left[channel] == 0 && _right[channel] == 0)
                continue;

            for (int i = 0; i < frames; i++)
                source[i] = interleaved[channels * i + channel];

            float[] filtered = InputFilter.RemoveDc(source, sampleRate);
            Add(result[0], filtered, _left[channel]);
            Add(result[1], filtered, _right[channel]);
        }

        return result;
    }

    private static void Add(float[] sum, float[] samples, float factor)
    {
        if (factor == 0)
            return;

        for (int i = 0; i < sum.Length; i++)
            sum[i] += samples[i] * factor;
    }

    private static (float[] Left, float[] Right) GetFactors(int channels, uint mask)
    {
        const uint front = FrontLeft | FrontRight;
        if (uint.PopCount(mask) != channels || (mask & front) != front)
            mask = DefaultMasks[channels - 3];

        var left = new float[channels];
        var right = new float[channels];
        for (int channel = 0; channel < channels; channel++)
        {
            uint speaker = mask & (0 - mask);
            mask &= mask - 1;

            // The others, for example the subwoofer and the one in the middle behind, are left out.
            (left[channel], right[channel]) = speaker switch
            {
                FrontLeft => (1f, 0f),
                FrontRight => (0f, 1f),
                FrontCenter => (Reduced, Reduced),
                BackLeft or FrontLeftOfCenter or SideLeft => (Reduced, 0f),
                BackRight or FrontRightOfCenter or SideRight => (0f, Reduced),
                _ => (0f, 0f),
            };
        }

        return (left, right);
    }
}
