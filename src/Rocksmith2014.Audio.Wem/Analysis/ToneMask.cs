namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>What the ear cannot hear next to the tones of a block (_vp_tonemask in psy.c of libvorbis).</summary>
internal static class ToneMask
{
    private const float Nothing = -9999f;
    private const float AthBelowPeak = -100.00001f;
    private const float LowestAth = -140f;
    private const float HighestMask = -24.000006f;
    private const float LoudestCurve = 95.00001f;
    private const float FirstLevel = 30f;
    private const int LinesPerEighth = 8;
    private const int OctaveShift = 5;
    private const int CurveCenter = 16;

    /// <param name="look">Settings of the block.</param>
    /// <param name="spectrum">Level of each bin in dB.</param>
    /// <param name="mask">Gets the mask.</param>
    /// <param name="overallPeak">Loudest bin of all channels, falling slowly over time.</param>
    /// <param name="peak">Loudest bin of this channel.</param>
    public static void Calculate(PsyLook look, ReadOnlySpan<float> spectrum, Span<float> mask, float overallPeak, float peak)
    {
        float ath = peak + AthBelowPeak;
        if (ath < LowestAth)
            ath = LowestAth;
        for (int i = 0; i < mask.Length; i++)
            mask[i] = look.Ath[i] + ath;

        Span<float> seed = stackalloc float[look.OctaveLines];
        seed.Fill(Nothing);
        AddCurves(look, spectrum, mask, seed, LoudestCurve - overallPeak);
        Spread(seed);
        ToBins(look, seed, mask);
    }

    private static void AddCurves(PsyLook look, ReadOnlySpan<float> spectrum, ReadOnlySpan<float> mask, Span<float> seed, float offset)
    {
        for (int i = 0; i < spectrum.Length; i++)
        {
            float max = spectrum[i];
            int octave = look.Octave[i];
            while (i + 1 < spectrum.Length && look.Octave[i + 1] == octave)
            {
                i++;
                if (spectrum[i] > max)
                    max = spectrum[i];
            }

            if (max + 6f > mask[i])
                AddCurve(seed, look.ToneCurve(octave >> OctaveShift, (int)((max + offset - FirstLevel) * 0.1f)), max, octave - look.FirstOctave);
        }
    }

    private static void AddCurve(Span<float> seed, ReadOnlySpan<float> curve, float level, int line)
    {
        int first = (int)curve[0];
        int last = (int)curve[1];
        ReadOnlySpan<float> values = curve[2..];
        int at = line + (first - CurveCenter) * LinesPerEighth - (LinesPerEighth >> 1);
        for (int i = first; i < last; i++)
        {
            if (at > 0 && at < seed.Length)
            {
                float value = level + values[i];
                if (seed[at] < value)
                    seed[at] = value;
            }

            at += LinesPerEighth;
            if (at >= seed.Length)
                break;
        }
    }

    /// <summary>Widens each value to the lines above it, unless a higher one follows.</summary>
    private static void Spread(Span<float> seed)
    {
        Span<int> positions = stackalloc int[seed.Length];
        Span<float> values = stackalloc float[seed.Length];
        int count = 0;
        for (int i = 0; i < seed.Length; i++)
        {
            while (count >= 2
                && seed[i] >= values[count - 1]
                && i < positions[count - 1] + LinesPerEighth
                && values[count - 1] <= values[count - 2]
                && i < positions[count - 2] + LinesPerEighth)
            {
                count--;
            }

            positions[count] = i;
            values[count++] = seed[i];
        }

        int at = 0;
        for (int i = 0; i < count; i++)
        {
            int end = i < count - 1 && values[i + 1] > values[i] ? positions[i + 1] : positions[i] + LinesPerEighth + 1;
            end = Math.Min(end, seed.Length);
            for (; at < end; at++)
                seed[at] = values[i];
        }
    }

    private static void ToBins(PsyLook look, ReadOnlySpan<float> seed, Span<float> mask)
    {
        int[] octave = look.Octave;
        int bin = 0;
        int at = octave[0] - look.FirstOctave - (LinesPerEighth >> 1);
        while (bin + 1 < mask.Length)
        {
            float lowest = seed[at];
            int end = ((octave[bin] + octave[bin + 1]) >> 1) - look.FirstOctave;
            if (lowest > HighestMask)
                lowest = HighestMask;
            while (at + 1 <= end)
            {
                at++;
                if ((seed[at] > Nothing && seed[at] < lowest) || lowest == Nothing)
                    lowest = seed[at];
            }

            for (end = at + look.FirstOctave; bin < mask.Length && octave[bin] <= end; bin++)
            {
                if (mask[bin] < lowest)
                    mask[bin] = lowest;
            }
        }

        for (; bin < mask.Length; bin++)
        {
            if (mask[bin] < seed[^1])
                mask[bin] = seed[^1];
        }
    }
}
