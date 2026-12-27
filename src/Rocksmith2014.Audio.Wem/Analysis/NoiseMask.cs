namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>What the ear cannot hear below the noise of a block (_vp_noisemask in psy.c of aoTuV).</summary>
internal sealed class NoiseMask
{
    private const int MaxBins = Block.LongSize / 2;
    private const float LevelOffset = 140f;

    private readonly float[] _n = new float[MaxBins];
    private readonly float[] _x = new float[MaxBins];
    private readonly float[] _xx = new float[MaxBins];
    private readonly float[] _y = new float[MaxBins];
    private readonly float[] _xy = new float[MaxBins];
    private readonly float[] _rest = new float[MaxBins];

    /// <summary>
    /// Calculates the mask. <paramref name="noise"/> gets the smoothed level and <paramref name="height"/> how far
    /// the bins stick out of it.
    /// </summary>
    public void Calculate(PsyLook look, BlockKind kind, ReadOnlySpan<float> levels, Span<float> mask, Span<float> noise, Span<float> height)
    {
        int bins = look.Bins;
        Span<float> rest = _rest.AsSpan(0, bins);
        Smooth(look.Bark, levels, noise, LevelOffset, 0);
        for (int i = 0; i < bins; i++)
            rest[i] = levels[i] - noise[i];

        Smooth(look.Bark, rest, height, 0f, look.NoiseWindow);
        for (int i = 0; i < bins; i++)
            noise[i] = levels[i] - rest[i];

        if (kind <= BlockKind.Padding)
            LowerShortPeaks(look, levels, noise);
        else if (kind == BlockKind.Transition)
            LowerLongPeaks(look, noise);

        for (int i = 0; i < bins; i++)
            mask[i] = noise[i] + look.NoiseCompand[CompandIndex(height[i], look.NoiseCompand.Length)];
    }

    /// <summary>
    /// Lowers the mask when a long block starts loud and then gets nearly silent. The noise of the start would be
    /// heard in the silent part (_postnoise_detection in psy.c of aoTuV).
    /// </summary>
    public static void LowerAfterImpulse(PsyLook look, ReadOnlySpan<float> samples, Span<float> mask)
    {
        const double Silence = 0.01;
        const double SilentPartWeight = 15;
        const float Smallest = 0.1f;
        const float Largest = 30f;
        const int Limit = 640;
        const int Group = 32;

        int quarter = samples.Length / 4;
        double before = SumOfHeights(samples.Slice(quarter, quarter));
        double after = SumOfHeights(samples.Slice(2 * quarter, quarter));
        if (after / quarter > Silence)
            return;

        before *= before;
        after *= after;
        after *= SilentPartWeight;
        float reduction = (float)(before - after);
        if (before <= after || reduction < Smallest)
            return;

        for (int start = 0; start < Limit; start += Group)
        {
            float limited = Math.Min(Math.Min(reduction, Largest), look.NoiseOffset[start] + Largest);
            if (limited <= 0)
                continue;

            foreach (ref float value in mask.Slice(start, Group))
                value -= limited;
        }
    }

    private static double SumOfHeights(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float sample in samples)
            sum += Math.Abs(sample);

        return sum;
    }

    public static int CompandIndex(float height, int count) => Math.Clamp((int)(height + 0.5), 0, count - 1);

    /// <summary>Fits a line through the bins around each bin, weighted by level (bark_noise_hybridmp).</summary>
    private void Smooth(int[] bark, ReadOnlySpan<float> f, Span<float> result, float offset, int fixedWidth)
    {
        int n = f.Length;
        AddUp(f, offset);

        float a = 0, b = 0, d = 1;
        int i = 0;
        for (; i < n; i++)
        {
            int low = bark[i] >> 16;
            int high = bark[i] & 0xFFFF;
            if (high >= n)
                break;

            FitLine(low, high, ref a, ref b, ref d);
            result[i] = Math.Max((a + i * b) / d, 0f) - offset;
        }

        for (; i < n; i++)
            result[i] = Math.Max((a + i * b) / d, 0f) - offset;

        if (fixedWidth <= 0)
            return;

        for (i = 0; i < n; i++)
        {
            int high = i + fixedWidth / 2;
            if (high < n)
                FitLine(high - fixedWidth, high, ref a, ref b, ref d);

            float value = (a + i * b) / d - offset;
            if (value < result[i])
                result[i] = value;
        }
    }

    private void AddUp(ReadOnlySpan<float> f, float offset)
    {
        float y = Math.Max(f[0] + offset, 1f);
        float w = y * y * 0.5f;
        float sumN = w, sumX = w, sumXX = 0, sumY = w * y, sumXY = 0;
        for (int i = 0; ; )
        {
            _n[i] = sumN;
            _x[i] = sumX;
            _xx[i] = sumXX;
            _y[i] = sumY;
            _xy[i] = sumXY;

            if (++i == f.Length)
                return;

            float x = i;
            y = Math.Max(f[i] + offset, 1f);
            w = y * y;
            sumN += w;
            sumX += w * x;
            sumXX += w * x * x;
            sumY += w * y;
            sumXY += w * x * y;
        }
    }

    /// <summary>The line is (a + x * b) / d. Ranges below bin 0 are mirrored.</summary>
    private void FitLine(int low, int high, ref float a, ref float b, ref float d)
    {
        float n, x, xx, y, xy;
        if (low < 0)
        {
            low = -low;
            n = _n[high] + _n[low];
            x = _x[high] - _x[low];
            xx = _xx[high] + _xx[low];
            y = _y[high] + _y[low];
            xy = _xy[high] - _xy[low];
        }
        else
        {
            n = _n[high] - _n[low];
            x = _x[high] - _x[low];
            xx = _xx[high] - _xx[low];
            y = _y[high] - _y[low];
            xy = _xy[high] - _xy[low];
        }

        a = y * xx - x * xy;
        b = n * xy - x * y;
        d = n * xx - x * x;
    }

    /// <summary>Lowers the noise level around strong single peaks, so tones in short blocks keep more detail.</summary>
    private static void LowerShortPeaks(PsyLook look, ReadOnlySpan<float> levels, Span<float> noise)
    {
        const int Limit = 70;
        const float Quiet = -70f;
        const float Threshold = 9f;

        Span<float> smooth = stackalloc float[levels.Length];
        Span<float> reduction = stackalloc float[levels.Length];
        reduction.Clear();
        for (int i = 0; i < Limit + 4; i++)
            smooth[i] = levels[i] >= Quiet ? levels[i] : (levels[i] - Quiet) * 0.1f + Quiet;

        for (int peak = 4; peak < Limit; peak++)
        {
            if (levels[peak - 1] >= levels[peak] || levels[peak + 1] >= levels[peak])
                continue;

            int left = peak - 1;
            for (int i = left; i > peak - 3 && levels[i] <= levels[i + 1]; i--)
                left = i;
            int right = peak + 1;
            while (right < peak + 4 && levels[right] <= levels[right - 1])
                right++;
            right--;

            float height = Math.Max(smooth[peak] - smooth[left], smooth[peak] - smooth[right]);
            if (height > Threshold)
            {
                if (noise[peak] < levels[peak])
                    height = (height - Threshold) * 0.6f;
                for (int i = left; i <= right; i++)
                    reduction[i] = Math.Max(reduction[i], height);
            }

            peak = right;
        }

        for (int i = 3; i < Limit; i++)
        {
            float cap = Math.Min(look.PeakCap[i], look.NoiseOffset[i] + Math.Abs(look.NoiseOffset[0]));
            noise[i] -= Math.Min(reduction[i], cap);
        }
    }

    /// <summary>The same for long blocks next to short ones, in groups of eight bins.</summary>
    private static void LowerLongPeaks(PsyLook look, Span<float> noise)
    {
        const int Limit = 560;
        const int Group = 8;
        const float Threshold = 2f;

        Span<float> means = stackalloc float[Limit / Group];
        for (int i = 0; i < means.Length; i++)
        {
            double sum = 0;
            foreach (float value in noise.Slice(i * Group, Group))
                sum += value;
            means[i] = (float)(sum / Group);
        }

        for (int i = 2; i < means.Length - 2; i++)
        {
            if (means[i] >= means[i + 1] || means[i + 2] >= means[i + 1])
                continue;

            bool startsHere = means[i - 1] >= means[i];
            float height = means[i + 1] - (startsHere ? means[i] : means[i - 1]);
            if (height <= Threshold)
                continue;

            int peak = (i + 1) * Group;
            float cap = Math.Min(look.PeakCap[peak], look.NoiseOffset[peak] + Math.Abs(look.NoiseOffset[0]));
            height = Math.Min(height - Threshold, cap);
            int start = (startsHere ? i - 1 : i - 2) * Group;
            int end = Math.Min(noise.Length - 1, (i + 4) * Group);
            for (int bin = start; bin <= end; bin++)
                noise[bin] -= height;
        }
    }
}
