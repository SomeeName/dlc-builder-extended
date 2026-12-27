namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>What the analysis finds out about one channel of a block.</summary>
internal sealed class ChannelAnalysis
{
    private const int MaxBins = Block.LongSize / 2;

    /// <summary>MDCT coefficients, already lowered where the noise allows it.</summary>
    public readonly float[] Coefficients = new float[MaxBins];

    /// <summary>Level of each coefficient in dB.</summary>
    public readonly float[] Levels = new float[MaxBins];

    /// <summary>The level below which nothing can be heard, in dB.</summary>
    public readonly float[] Mask = new float[MaxBins];

    /// <summary>How much louder than in the last block a bin is, for bins that stick out. Used for the stereo coupling.</summary>
    public readonly float[] Rise = new float[MaxBins];
}

/// <summary>Transforms the blocks and calculates their masks (mapping0.c and psy.c of aoTuV).</summary>
internal sealed class BlockAnalyzer
{
    private const int MaxBins = Block.LongSize / 2;
    private const float PeakFallPerSecond = -6f;
    private const int RiseLimit = 664;

    /// <summary>Extra level for the stereo coupling per compand step.</summary>
    private static readonly int[] StereoCompand =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14, 15, 15, 15, 16, 16, 16,
        17, 17, 18, 18, 18, 19, 19, 19, 20, 21, 22, 23, 24, 25,
    ];

    private readonly int _sampleRate;
    private readonly Mdct _shortMdct = new(Block.ShortSize);
    private readonly Mdct _longMdct = new(Block.LongSize);
    private readonly RealFft _shortFft = new(Block.ShortSize);
    private readonly RealFft _longFft = new(Block.LongSize);
    private readonly NoiseMask _noiseMask = new();
    private readonly ShortBlockMemory _memory;

    private readonly float[] _samples = new float[Block.LongSize];
    private readonly float[][] _spectra;
    private readonly float[] _noiseCurve = new float[MaxBins];
    private readonly float[] _toneCurve = new float[MaxBins];
    private readonly float[] _smoothed = new float[MaxBins];
    private readonly float[] _height = new float[MaxBins];

    private float _overallPeak = -9999f;
    private BlockKind _lastKind = BlockKind.Impulse;

    public ChannelAnalysis[] Channels { get; }

    public BlockAnalyzer(int channels, int sampleRate)
    {
        _sampleRate = sampleRate;
        Channels = [.. Enumerable.Range(0, channels).Select(_ => new ChannelAnalysis())];
        _spectra = [.. Channels.Select(_ => new float[MaxBins])];
        _memory = new ShortBlockMemory(channels);
    }

    public void Analyze(in Block block, float[][] pcm)
    {
        int bins = block.Size / 2;
        _overallPeak += (float)bins / _sampleRate * PeakFallPerSecond;

        Span<float> peaks = stackalloc float[Channels.Length];
        for (int channel = 0; channel < Channels.Length; channel++)
        {
            peaks[channel] = Transform(block, pcm[channel], Channels[channel], _spectra[channel]);
            _overallPeak = Math.Max(_overallPeak, peaks[channel]);
        }

        bool afterImpulse = block.Kind == BlockKind.Transition && _lastKind == BlockKind.Impulse;
        PsyLook look = PsyLook.For(block.Kind);
        for (int channel = 0; channel < Channels.Length; channel++)
        {
            ChannelAnalysis result = Channels[channel];
            Span<float> noise = _noiseCurve.AsSpan(0, bins);
            Span<float> tone = _toneCurve.AsSpan(0, bins);
            ReadOnlySpan<float> levels = result.Levels.AsSpan(0, bins);
            _noiseMask.Calculate(look, block.Kind, levels, noise, _smoothed.AsSpan(0, bins), _height.AsSpan(0, bins));
            if (afterImpulse)
                NoiseMask.LowerAfterImpulse(look, pcm[channel].AsSpan(block.Start, block.Size), noise);
            ToneMask.Calculate(look, _spectra[channel].AsSpan(0, bins), tone, _overallPeak, peaks[channel]);

            if (block.IsLong)
                FindRises(result, _memory.LastLevels(channel));
            else
                result.Rise.AsSpan(0, bins).Clear();

            _memory.Mix(channel, look, block, noise, tone, result);
        }

        _memory.Advance(block.Kind);
        _lastKind = block.Kind;
    }

    /// <summary>Calculates the coefficients, their levels and the FFT spectrum. Returns the loudest bin.</summary>
    private float Transform(in Block block, float[] pcm, ChannelAnalysis result, float[] spectrum)
    {
        int n = block.Size;
        Span<float> samples = _samples.AsSpan(0, n);
        pcm.AsSpan(block.Start, n).CopyTo(samples);
        BlockWindow.Apply(block, samples);

        (block.IsLong ? _longMdct : _shortMdct).Forward(samples, result.Coefficients);
        for (int i = 0; i < n / 2; i++)
            result.Levels[i] = (float)(Decibel.From(result.Coefficients[i]) + 0.345);

        (block.IsLong ? _longFft : _shortFft).Forward(samples);
        float scale = (float)(Decibel.From(4f / n) + 0.345);
        float peak = spectrum[0] = (float)((double)(scale + Decibel.From(samples[0])) + 0.345);
        for (int i = 1; i < n / 2; i++)
        {
            float re = samples[2 * i - 1];
            float im = samples[2 * i];
            spectrum[i] = (float)((double)(scale + 0.5f * Decibel.From(re * re + im * im)) + 0.345);
            peak = Math.Max(peak, spectrum[i]);
        }

        return Math.Min(peak, 0f);
    }

    private void FindRises(ChannelAnalysis result, ReadOnlySpan<float> lastLevels)
    {
        const float AboveNoise = 12f;
        const float SmallestRise = 1f;

        Span<float> rises = result.Rise;
        rises.Clear();
        for (int i = 0; i < RiseLimit; i++)
        {
            float noise = _smoothed[i] + StereoCompand[NoiseMask.CompandIndex(_height[i], StereoCompand.Length)];
            float rise = result.Levels[i] - lastLevels[i];
            if (result.Levels[i] - noise >= AboveNoise && rise >= SmallestRise)
                rises[i] = rise;
        }
    }
}
