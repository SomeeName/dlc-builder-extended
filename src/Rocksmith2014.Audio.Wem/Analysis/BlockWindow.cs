namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>Fades a block in and out so that neighbouring blocks add up.</summary>
internal static class BlockWindow
{
    private static readonly float[] Short = EncoderTables.Floats("Window256");
    private static readonly float[] Long = EncoderTables.Floats("Window2048");

    public static void Apply(in Block block, Span<float> samples)
    {
        int n = block.Size;
        float[] left = block.IsLong && block.PreviousIsLong ? Long : Short;
        float[] right = block.IsLong && block.NextIsLong ? Long : Short;

        int leftStart = n / 4 - left.Length / 2;
        samples[..leftStart].Clear();
        for (int i = 0; i < left.Length; i++)
            samples[leftStart + i] *= left[i];

        int rightStart = n / 2 + n / 4 - right.Length / 2;
        for (int i = 0; i < right.Length; i++)
            samples[rightStart + i] *= right[right.Length - 1 - i];
        samples[(rightStart + right.Length)..].Clear();
    }
}
