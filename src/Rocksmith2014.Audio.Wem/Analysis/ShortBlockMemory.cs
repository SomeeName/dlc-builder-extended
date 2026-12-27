namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// Joins the noise and tone curves to the final mask (_vp_offset_and_mix in psy.c of aoTuV).
/// In short blocks with a transient it also looks at the levels of the blocks before, because the ear is less
/// sensitive for a moment after a loud sound.
/// </summary>
internal sealed class ShortBlockMemory(int channels)
{
    private const int ShortBins = Block.ShortSize / 2;
    private const int LongBins = Block.LongSize / 2;
    private const int BinsPerShortBin = LongBins / ShortBins;

    private const float ToneOffset = 8.999997f;
    private const float HighestNoise = -24.000006f;
    private const float SideGain = 1.205f;
    private const float NoiseThreshold = -17.2f;
    private const float LowestLevel = -140f;
    private const int MaxTail = 8;
    private const int PeakChaseLimit = 83;

    /// <summary>How far a loud bin reaches up when the history is relaxed.</summary>
    private static readonly int[] RelaxWidths = BuildRelaxWidths();

    private sealed class ChannelMemory
    {
        public readonly float[] Levels = new float[LongBins];
        public readonly float[] History = new float[ShortBins];
    }

    /// <summary>How strongly a short block with a transient keeps the mask of the blocks before.</summary>
    private readonly record struct Hold(bool Active, float Weight, float Bias, float Chase);

    private readonly ChannelMemory[] _channels = [.. Enumerable.Range(0, channels).Select(_ => new ChannelMemory())];
    private BlockKind _previousKind;
    private int _run;
    private int _tail;

    public ReadOnlySpan<float> LastLevels(int channel) => _channels[channel].Levels;

    public void Mix(int channel, PsyLook look, in Block block, ReadOnlySpan<float> noise, ReadOnlySpan<float> tone, ChannelAnalysis result)
    {
        ChannelMemory memory = _channels[channel];
        if (block.IsLong)
        {
            for (int i = 0; i < LongBins; i++)
            {
                float value = Math.Min(noise[i] + look.NoiseOffset[i], HighestNoise);
                result.Mask[i] = Math.Max(value, tone[i] + ToneOffset);
                LowerCoefficient(result, i, value);
            }

            KeepLongLevels(memory, result.Levels, block.NextIsLong);
            return;
        }

        MixShort(memory, look, block.Kind, noise, tone, result);
        KeepShortLevels(memory, result.Levels, block.NextIsLong);
    }

    /// <summary>Counts how long the current kind of block lasts. Call once per block, after all channels.</summary>
    public void Advance(BlockKind kind)
    {
        if (kind >= BlockKind.Transition)
            _tail = 0;

        if (_previousKind == BlockKind.Impulse && kind == BlockKind.Padding)
            _tail = 1;
        else if (_tail is > 0 and < MaxTail)
            _tail++;

        _run = _previousKind == kind ? _run + 1 : 1;
        _previousKind = kind;
    }

    /// <summary>Coefficients near or below the noise are lowered a little, which saves bits and hides noise.</summary>
    private static void LowerCoefficient(ChannelAnalysis result, int i, float noise)
    {
        float distance = noise - result.Levels[i];
        float factor;
        if (distance > NoiseThreshold)
        {
            factor = (float)(1.0 - (distance - NoiseThreshold) * 0.005 * SideGain);
            if (factor < 0f)
                factor = 0.0001f;
        }
        else
        {
            factor = (float)(1.0 - (distance - NoiseThreshold) * 0.0003 * SideGain);
        }

        result.Coefficients[i] *= factor;
    }

    private void MixShort(ChannelMemory memory, PsyLook look, BlockKind kind, ReadOnlySpan<float> noise, ReadOnlySpan<float> tone, ChannelAnalysis result)
    {
        Hold hold = FindHold(kind);
        if (hold.Active)
            RelaxHistory(memory, result.Levels);

        for (int i = 0; i < ShortBins; i++)
        {
            float value = Math.Min(noise[i] + look.NoiseOffset[i], HighestNoise);
            float toneValue = tone[i] + ToneOffset;
            float level = result.Levels[i];
            float last = memory.Levels[i];
            if (hold.Active && toneValue < value && last < value && memory.History[i] + hold.Bias < level)
            {
                memory.History[i] = level;
                value = HoldMask(hold, i, value, ref toneValue, level, last);
            }

            result.Mask[i] = Math.Max(value, toneValue);
            LowerCoefficient(result, i, value);
        }
    }

    /// <summary>Pulls the noise value down towards the level of the block before.</summary>
    private float HoldMask(in Hold hold, int bin, float value, ref float toneValue, float level, float last)
    {
        float weight = last >= level ? 0f : hold.Weight;
        bool strongRise = _tail == 0 && bin < PeakChaseLimit && value - last > 20f && level - last > 25f;
        if (strongRise && toneValue > -100f && level - toneValue < 48f)
        {
            float rise = level - last;
            float reduction = rise >= 35f ? hold.Chase : (35f - rise) * 0.1f * hold.Chase;
            toneValue = Math.Max(toneValue - reduction, -100f);
            if (level - toneValue > 48f)
                toneValue = level - 48f;
        }

        float width = 30f;
        if (bin <= 6)
        {
            weight *= bin <= 3 ? 0.3f : 0.5f;
            width = 10f;
        }
        else if (bin <= 8)
        {
            width = 20f;
        }

        float gap = value - toneValue;
        if (gap > width)
            gap = width + (gap - width) * 0.1f;

        float held = Math.Max(value - gap * weight, last);
        if (strongRise)
        {
            float distance = held - Math.Max(last, LowestLevel);
            if (distance > 20f)
                held -= (distance - 20f) * 0.2f;
        }

        return held;
    }

    private Hold FindHold(BlockKind kind)
    {
        const int LongRun = 8;
        if (kind != BlockKind.Impulse)
            return default;

        double weight;
        float bias;
        float chase;
        if (_previousKind != BlockKind.Impulse)
            (weight, bias, chase) = (0.7, 0f, 8f);
        else if (_run >= LongRun)
            (weight, bias, chase) = (0.3, 25f, 0f);
        else
            (weight, bias, chase) = (0.7 - (_run - 1) / 17.0, _run * 3, LongRun - _run);

        if (_tail != 0)
            weight *= _tail / (double)MaxTail;

        return new Hold(true, (float)weight, bias, chase);
    }

    private void RelaxHistory(ChannelMemory memory, ReadOnlySpan<float> levels)
    {
        const float Step = 5f;
        const float Slope = 75f;

        ReadOnlySpan<float> source = _previousKind != BlockKind.Impulse ? memory.Levels : memory.History;
        float[] history = memory.History;
        for (int i = 0; i < ShortBins; i++)
            history[i] = source[i] - Step;

        for (int i = 0; i < ShortBins; i++)
        {
            int width = RelaxWidths[i];
            for (int j = 1; j < width && i + j < ShortBins; j++)
            {
                if (levels[i] - j * Slope / width > history[i + j])
                    history[i + j] += Step / RelaxWidths[i + j];
            }
        }
    }

    private static int[] BuildRelaxWidths()
    {
        const int Widest = 25;
        List<int> widths = [1, 1, 1, 1, 1, 1, 1, 1];
        for (int width = 2; width < Widest; width++)
            widths.AddRange([width, width, width, width]);
        widths.AddRange([Widest, Widest, Widest]);
        for (int width = Widest - 1; width > 0; width--)
            widths.Add(width);
        widths.Add(1);
        return [.. widths];
    }

    private static void KeepShortLevels(ChannelMemory memory, ReadOnlySpan<float> levels, bool nextIsLong)
    {
        if (!nextIsLong)
        {
            levels[..ShortBins].CopyTo(memory.Levels);
            return;
        }

        for (int i = 0; i < ShortBins; i++)
            memory.Levels.AsSpan(i * BinsPerShortBin, BinsPerShortBin).Fill(levels[i]);
    }

    private static void KeepLongLevels(ChannelMemory memory, ReadOnlySpan<float> levels, bool nextIsLong)
    {
        levels.CopyTo(memory.Levels);
        if (nextIsLong)
            return;

        for (int i = 0; i < ShortBins; i++)
        {
            float lowest = levels[i * BinsPerShortBin];
            foreach (float level in levels.Slice(i * BinsPerShortBin, BinsPerShortBin))
                lowest = Math.Min(lowest, level);
            memory.Levels[i] = lowest;
        }
    }
}
