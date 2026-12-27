using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// Changes the sample rate the way Wwise does: the "medium" sinc converter of libsamplerate (src_sinc.c).
/// The order of the calculations is kept, so the results have the same bits.
/// </summary>
internal static class Resampler
{
    /// <summary>Table entries per input sample.</summary>
    private const int Increment = 491;

    /// <summary>Positions in the table are fixed-point numbers with 12 bits after the point.</summary>
    private const double One = 4096;

    /// <summary>The filter, with a zero at the end for the interpolation.</summary>
    private static readonly float[] Table = [.. MemoryMarshal.Cast<byte, float>(Resources.Read("Resampler.bin")), 0f];

    /// <summary>The filter ends at its last entry before the zero.</summary>
    private static readonly int LastPosition = (Table.Length - 2) * (int)One;

    /// <summary>The factors for one position between two input samples.</summary>
    /// <param name="Left">For the samples up to the position, the farthest first.</param>
    /// <param name="Right">For the samples after the position, the farthest first.</param>
    private sealed record Weights(double[] Left, double[] Right);

    /// <summary>Number of samples per channel after the conversion.</summary>
    public static int OutputLength(int frames, int sourceRate, int targetRate)
    {
        (long length, long rest) = Math.DivRem((long)frames * targetRate, sourceRate);
        if (rest != 0 || sourceRate == targetRate)
            return (int)length;

        double ratio = (double)targetRate / sourceRate;
        int reach = (int)Math.Round((Table.Length - 1) / (double)Increment / Math.Min(ratio, 1.0)) + 1;
        return ResamplerLength.Count(frames, ratio, reach, (int)length);
    }

    /// <param name="left">First channel.</param>
    /// <param name="right">Second channel, or the first one again for a mono sound.</param>
    /// <param name="sourceRate">Sample rate of the channels.</param>
    /// <param name="targetRate">Sample rate of the result.</param>
    public static (float[] Left, float[] Right) Convert(float[] left, float[] right, int sourceRate, int targetRate)
    {
        double ratio = (double)targetRate / sourceRate;
        double tableStep = Increment * Math.Min(ratio, 1.0);
        double scale = tableStep / Increment;
        int step = ToFixed(tableStep);

        // the sound with silence around it, both channels in turn
        int margin = LastPosition / step + 2;
        var input = new double[2 * (left.Length + 2 * margin)];
        for (int i = 0; i < left.Length; i++)
        {
            input[2 * (i + margin)] = left[i];
            input[2 * (i + margin) + 1] = right[i];
        }

        ReadOnlySpan<Vector128<double>> samples = MemoryMarshal.Cast<double, Vector128<double>>(input);
        int length = OutputLength(left.Length, sourceRate, targetRate);
        var outLeft = new float[length];
        var outRight = new float[length];

        // There are only a few hundred different positions between two samples, so their factors are kept.
        var known = new Dictionary<int, Weights>();
        for (int i = 0; i < length; i++)
        {
            (long whole, long part) = Math.DivRem((long)i * sourceRate, targetRate);
            int start = ToFixed((double)part / targetRate * tableStep);
            int current = margin + (int)whole;
            if (!known.TryGetValue(start, out Weights? weights))
                known[start] = weights = CreateWeights(start, step);

            Vector128<double> before = Vector128<double>.Zero;
            int at = current - weights.Left.Length + 1;
            foreach (double weight in weights.Left)
                before += Vector128.Create(weight) * samples[at++];

            Vector128<double> after = Vector128<double>.Zero;
            at = current + weights.Right.Length;
            foreach (double weight in weights.Right)
                after += Vector128.Create(weight) * samples[at--];

            Vector128<double> sum = Vector128.Create(scale) * (before + after);
            outLeft[i] = (float)sum[0];
            outRight[i] = (float)sum[1];
        }

        return (outLeft, outRight);
    }

    private static int ToFixed(double value) => (int)Math.Round(value * One);

    private static Weights CreateWeights(int start, int step)
    {
        return new Weights(Side(start, true), Side(step - start, false));

        // The sample exactly in the middle belongs to the left side only.
        double[] Side(int first, bool withZero)
        {
            int count = (LastPosition - first) / step;
            var weights = new List<double>(count + 1);
            for (int position = first + count * step; position > 0 || (withZero && position == 0); position -= step)
            {
                int index = position >> 12;
                double fraction = (position & 4095) * (1.0 / One);
                weights.Add(Table[index] + fraction * (Table[index + 1] - Table[index]));
            }

            return [.. weights];
        }
    }
}
