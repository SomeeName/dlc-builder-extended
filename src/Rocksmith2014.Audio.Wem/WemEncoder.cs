using Rocksmith2014.Audio.Wem.Analysis;
using Rocksmith2014.Audio.Wem.Container;
using Rocksmith2014.Audio.Wem.Vorbis;

namespace Rocksmith2014.Audio.Wem;

/// <summary>Encodes sound as Wwise Vorbis (48 kHz stereo) for Rocksmith 2014.</summary>
public static class WemEncoder
{
    /// <summary>Sample rate of the result. Other rates are converted to it.</summary>
    public const int SampleRate = 48000;

    private const int LowestSourceRate = 8000;
    private const int HighestSourceRate = 192000;

    private const int Channels = 2;
    private const int MaxBins = Block.LongSize / 2;

    /// <summary>Encodes a wave file with up to eight channels and returns the bytes of the wem file.</summary>
    /// <exception cref="InvalidDataException">The file cannot be read.</exception>
    /// <exception cref="ArgumentException">The sound is empty or cannot be encoded.</exception>
    public static byte[] EncodeWav(ReadOnlySpan<byte> wavFile)
    {
        (float[] samples, WaveFormat format) = WavReader.Read(wavFile);
        return Encode(samples, format);
    }

    /// <summary>Encodes 16-bit samples and returns the bytes of the wem file.</summary>
    /// <param name="interleaved">The samples; in a stereo sound left and right in turn.</param>
    /// <param name="sourceChannels">1 for mono, 2 for stereo, up to 8 in the order of a wave file. The result is always stereo.</param>
    /// <param name="sourceRate">Sample rate of the samples.</param>
    public static byte[] Encode(ReadOnlySpan<short> interleaved, int sourceChannels = Channels, int sourceRate = SampleRate)
    {
        var samples = new float[interleaved.Length];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = interleaved[i] / 32768f;

        return Encode(samples, sourceChannels, sourceRate);
    }

    /// <summary>Encodes samples from -1 to 1 and returns the bytes of the wem file.</summary>
    /// <inheritdoc cref="Encode(ReadOnlySpan{short}, int, int)"/>
    public static byte[] Encode(ReadOnlySpan<float> interleaved, int sourceChannels = Channels, int sourceRate = SampleRate) =>
        Encode(interleaved, new WaveFormat(sourceChannels, sourceRate));

    private static byte[] Encode(ReadOnlySpan<float> interleaved, WaveFormat format)
    {
        (int sourceChannels, int sourceRate, _, _) = format;
        if (sourceChannels is < 1 or > StereoMixer.MostChannels)
            throw new ArgumentException($"The sound must have from 1 to {StereoMixer.MostChannels} channels, this one has {sourceChannels}.");
        if (sourceRate is < LowestSourceRate or > HighestSourceRate)
            throw new ArgumentException($"The sample rate must be from {LowestSourceRate} to {HighestSourceRate} Hz, this sound has {sourceRate} Hz.");

        int frames = interleaved.Length / sourceChannels;
        if (interleaved.Length % sourceChannels != 0)
            throw new ArgumentException("The channels have different lengths.");
        if (Resampler.OutputLength(frames, sourceRate, SampleRate) == 0)
            throw new ArgumentException("The sound is empty.");
        foreach (float sample in interleaved)
        {
            if (!float.IsFinite(sample))
                throw new ArgumentException("The sound has a sample that is infinite or not a number.");
        }

        var mixer = new StereoMixer(sourceChannels, format.ChannelMask);
        float[][] channels = mixer.Mix(interleaved, sourceRate);
        if (sourceRate != SampleRate)
        {
            (channels[0], channels[1]) = Resampler.Convert(channels[0], channels[1], sourceRate, SampleRate);
            frames = channels[0].Length;
        }

        foreach (float[] samples in channels)
            InputFilter.RoundTo16Bits(samples);

        VorbisSetup setup = VorbisSetup.Stereo48;
        return WemWriter.Write(setup.Packet, EncodePackets(setup, channels), frames, SampleRate, format.ValidBits, mixer.Reduction);
    }

    private static List<(byte[] Data, int Samples)> EncodePackets(VorbisSetup setup, float[][] channels)
    {
        (float[][] pcm, List<Block> blocks) = BlockPlanner.Plan(channels);

        var analyzer = new BlockAnalyzer(Channels, SampleRate);
        FloorEncoder[] floors = [CreateFloor(false), CreateFloor(true)];
        ResidueEncoder[] residues = [new(setup.Residues[0], setup.Books), new(setup.Residues[1], setup.Books)];
        var coupler = new StereoCoupler();
        float[][] coefficients = [.. analyzer.Channels.Select(channel => channel.Coefficients)];
        float[][] rises = [.. analyzer.Channels.Select(channel => channel.Rise)];
        float[][] curves = [new float[MaxBins], new float[MaxBins]];
        int[][] coupled = [new int[MaxBins], new int[MaxBins]];
        Span<bool> used = stackalloc bool[Channels];

        var writer = new BitWriter();
        var packets = new List<(byte[], int)>(blocks.Count);
        foreach (Block block in blocks)
        {
            analyzer.Analyze(block, pcm);

            int size = block.IsLong ? 1 : 0;
            int bins = block.Size / 2;
            writer.Write((uint)size, 1);
            for (int channel = 0; channel < Channels; channel++)
            {
                ChannelAnalysis analysis = analyzer.Channels[channel];
                int[]? posts = floors[size].Fit(analysis.Mask.AsSpan(0, bins), analysis.Levels.AsSpan(0, bins));
                floors[size].Write(writer, posts, curves[channel]);
                used[channel] = posts is not null;
            }

            if (used[0] || used[1])
            {
                coupler.Couple(bins, coefficients, rises, curves, used, coupled);
                residues[size].Write(writer, coupled[0], coupled[1]);
            }

            int completed = packets.Count == 0 ? 0 : (Block.SizeOf(block.PreviousIsLong) + block.Size) / 4;
            packets.Add((writer.Finish(), completed));
        }

        return packets;

        FloorEncoder CreateFloor(bool isLong) =>
            new(setup.Floors[isLong ? 1 : 0], setup.Books, Block.SizeOf(isLong) / 2, isLong);
    }
}
