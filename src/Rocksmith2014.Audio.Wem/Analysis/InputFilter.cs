namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>Removes DC and rounds to 16 bits, as Wwise does with every sound.</summary>
internal static class InputFilter
{
    private const double CutoffHz = 20;

    /// <summary>High-pass filter at 20 Hz. It runs at the rate of the source.</summary>
    public static float[] RemoveDc(ReadOnlySpan<float> input, int sampleRate)
    {
        float feedback = (float)(1 - 2 * Math.PI * CutoffHz / sampleRate);
        var output = new float[input.Length];
        float lastInput = 0;
        float lastOutput = 0;
        for (int i = 0; i < input.Length; i++)
        {
            lastOutput = input[i] - lastInput + feedback * lastOutput;
            lastInput = input[i];
            output[i] = lastOutput;
        }

        return output;
    }

    public static void RoundTo16Bits(Span<float> samples)
    {
        foreach (ref float sample in samples)
            sample = Math.Clamp(MathF.Round(sample * 32767f), -32768f, 32767f) / 32768f;
    }
}
