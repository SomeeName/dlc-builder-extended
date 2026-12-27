namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// Looks for sudden jumps in loudness, 64 samples at a time (envelope.c of libvorbis).
/// A jump makes the encoder use short blocks around it.
/// </summary>
internal sealed class TransientDetector
{
    /// <summary>The energy in some band rises: the step itself and the next one need short blocks.</summary>
    public const int Attack = 1;

    /// <summary>The energy in some band drops: the step itself and the one before need short blocks.</summary>
    public const int Release = 2;

    public const int WindowSize = 128;

    private const int MinStretch = 2;
    private const int NearDcLength = 15;
    private const int HistoryLength = 17;

    private const float MinimumEnergy = -80f;
    private const float StretchPenalty = 0f;
    private const float AttackThresholdLow = 12f;
    private const float AttackThreshold = 10f;

    private static readonly int[] BandStart = [2, 4, 6, 9, 13, 17, 22, 12, 8, 3, 2, 1];
    private static readonly int[] BandLength = [4, 5, 6, 8, 8, 8, 8, 4, 4, 3, 2, 4];
    private static readonly float[] ReleaseThresholds = [-20, -20, -15, -15, -15, -15, -15, -15, -15, -20, -20, -20];

    private readonly Mdct _mdct = new(WindowSize);
    private readonly float[] _window = EncoderTables.Floats("TransientWindow");
    private readonly float[][] _bandWeights;
    private readonly float[] _bandScale;
    private readonly float[] _spectrum = new float[WindowSize];
    private readonly ChannelState[] _channels;

    private sealed class ChannelState
    {
        public readonly float[] NearDc = new float[NearDcLength];
        public float NearDcSum;
        public float NearDcPartialSum;
        public int NearDcIndex;
        public readonly float[][] History = [.. BandStart.Select(_ => new float[HistoryLength])];
        public int HistoryIndex;
    }

    public TransientDetector(int channels)
    {
        _channels = [.. Enumerable.Range(0, channels).Select(_ => new ChannelState())];
        float[] weights = EncoderTables.Floats("TransientBandWeights");
        _bandWeights = new float[BandStart.Length][];
        _bandScale = new float[BandStart.Length];
        for (int band = 0, at = 0; band < BandStart.Length; at += BandLength[band], band++)
        {
            _bandWeights[band] = weights[at..(at + BandLength[band])];
            float sum = 0;
            foreach (float weight in _bandWeights[band])
                sum += weight;
            _bandScale[band] = (float)(1.0 / sum);
        }
    }

    /// <summary>Checks one window of a channel. <paramref name="stretch"/> grows with the time since the last attack.</summary>
    public int Analyze(int channel, ReadOnlySpan<float> samples, int stretch)
    {
        ChannelState state = _channels[channel];
        Span<float> v = _spectrum;
        for (int i = 0; i < WindowSize; i++)
            v[i] = samples[i] * _window[i];
        _mdct.Forward(v, v);

        float decay = NearDcLevel(state, v);
        for (int i = 0; i < WindowSize / 2; i += 2)
        {
            float level = Decibel.From(v[i] * v[i] + v[i + 1] * v[i + 1]) * 0.5f;
            if (level < decay)
                level = decay;
            if (level < MinimumEnergy)
                level = MinimumEnergy;
            v[i >> 1] = level;
            decay -= 8f;
        }

        return CompareBands(state, v, stretch);
    }

    /// <summary>The level around DC over the last windows. It leaks into the neighbouring bins, so they are not looked at below it.</summary>
    private static float NearDcLevel(ChannelState state, ReadOnlySpan<float> v)
    {
        float energy = (float)(v[0] * v[0] + 0.7 * v[1] * v[1] + 0.2 * v[2] * v[2]);
        if (state.NearDcIndex == 0)
        {
            state.NearDcSum = state.NearDcPartialSum + energy;
            state.NearDcPartialSum = energy;
        }
        else
        {
            state.NearDcSum += energy;
            state.NearDcPartialSum += energy;
        }

        float sum = state.NearDcSum;
        state.NearDcSum -= state.NearDc[state.NearDcIndex];
        state.NearDc[state.NearDcIndex] = energy;
        state.NearDcIndex = (state.NearDcIndex + 1) % NearDcLength;
        return (float)(Decibel.From(sum * (1f / (NearDcLength + 1))) * 0.5 - 15.0);
    }

    private int CompareBands(ChannelState state, ReadOnlySpan<float> levels, int stretch)
    {
        int range = Math.Max(MinStretch, stretch / 2);
        float penalty = Math.Clamp(StretchPenalty - (stretch / 2 - MinStretch), 0f, StretchPenalty);
        int flags = 0;
        int now = state.HistoryIndex;
        for (int band = 0; band < BandStart.Length; band++)
        {
            float level = 0;
            float[] weights = _bandWeights[band];
            for (int i = 0; i < weights.Length; i++)
                level += levels[BandStart[band] + i] * weights[i];
            level *= _bandScale[band];

            float[] history = state.History[band];
            int at = (now + HistoryLength - 1) % HistoryLength;
            float newMax = Math.Max(level, history[at]);
            float newMin = Math.Min(level, history[at]);
            float oldMax = -99999f;
            float oldMin = 99999f;
            for (int i = 0; i < range; i++)
            {
                at = (at + HistoryLength - 1) % HistoryLength;
                oldMax = Math.Max(oldMax, history[at]);
                oldMin = Math.Min(oldMin, history[at]);
            }

            history[now] = level;

            if (newMax - oldMax > (band == 0 ? AttackThresholdLow : AttackThreshold) + penalty)
                flags |= Attack;
            if (newMin - oldMin < ReleaseThresholds[band] - penalty)
                flags |= Release;
        }

        state.HistoryIndex = (now + 1) % HistoryLength;
        return flags;
    }
}
