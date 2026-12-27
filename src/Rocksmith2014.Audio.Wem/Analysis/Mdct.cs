using System.Numerics;

namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// The forward MDCT of libvorbis (mdct.c). The order of the operations decides the last bits of the result,
/// so it follows the original step by step.
/// </summary>
internal sealed class Mdct
{
    private const float Cos3Pi8 = 0.38268343f;
    private const float Cos2Pi8 = 0.70710677f;
    private const float CosPi8 = 0.9238795f;

    private readonly int _n;
    private readonly int _log2;
    private readonly float[] _trig;
    private readonly int[] _bitReverse;
    private readonly float _scale;
    private readonly float[] _work;

    public Mdct(int n)
    {
        _n = n;
        _log2 = BitOperations.Log2((uint)n);
        _trig = EncoderTables.Floats($"MdctTrig{n}");
        _scale = 4f / n;
        _work = new float[n];
        _bitReverse = new int[n / 4];

        int mask = (1 << (_log2 - 1)) - 1;
        int top = 1 << (_log2 - 2);
        for (int i = 0; i < n / 8; i++)
        {
            int reversed = 0;
            for (int j = 0; top >> j != 0; j++)
            {
                if (((top >> j) & i) != 0)
                    reversed |= 1 << j;
            }

            _bitReverse[2 * i] = (~reversed & mask) - 1;
            _bitReverse[2 * i + 1] = reversed;
        }
    }

    /// <summary>Transforms n samples into n/2 coefficients. Input and output may be the same memory.</summary>
    public void Forward(ReadOnlySpan<float> input, Span<float> output)
    {
        int n = _n, n2 = n >> 1, n4 = n >> 2, n8 = n >> 3;
        float[] t = _trig;
        Span<float> w = _work;
        Span<float> w2 = w[n2..];

        int x0 = n2 + n4;
        int x1 = x0 + 1;
        int k = n2;
        int i = 0;
        for (; i < n8; i += 2)
        {
            x0 -= 4;
            k -= 2;
            float r0 = input[x0 + 2] + input[x1];
            float r1 = input[x0] + input[x1 + 2];
            w2[i] = r1 * t[k + 1] + r0 * t[k];
            w2[i + 1] = r1 * t[k] - r0 * t[k + 1];
            x1 += 4;
        }

        x1 = 1;
        for (; i < n2 - n8; i += 2)
        {
            k -= 2;
            x0 -= 4;
            float r0 = input[x0 + 2] - input[x1];
            float r1 = input[x0] - input[x1 + 2];
            w2[i] = r1 * t[k + 1] + r0 * t[k];
            w2[i + 1] = r1 * t[k] - r0 * t[k + 1];
            x1 += 4;
        }

        x0 = n;
        for (; i < n2; i += 2)
        {
            k -= 2;
            x0 -= 4;
            float r0 = -input[x0 + 2] - input[x1];
            float r1 = -input[x0] - input[x1 + 2];
            w2[i] = r1 * t[k + 1] + r0 * t[k];
            w2[i + 1] = r1 * t[k] - r0 * t[k + 1];
            x1 += 4;
        }

        Butterflies(w2, n2);
        ReverseBits(w);

        k = n2;
        x0 = n2;
        for (i = 0; i < n4; i++)
        {
            x0--;
            output[i] = (w[2 * i] * t[k] + w[2 * i + 1] * t[k + 1]) * _scale;
            output[x0] = (w[2 * i] * t[k + 1] - w[2 * i + 1] * t[k]) * _scale;
            k += 2;
        }
    }

    private void Butterflies(Span<float> x, int points)
    {
        int stages = _log2 - 6;
        for (int level = 0; level < stages; level++)
        {
            int size = points >> level;
            for (int j = 0; j < 1 << level; j++)
                ButterflyStage(x.Slice(size * j, size), 4 << level);
        }

        for (int j = 0; j < points; j += 32)
            Butterfly32(x.Slice(j, 32));
    }

    private void ButterflyStage(Span<float> x, int trigStep)
    {
        float[] t = _trig;
        int half = x.Length >> 1;
        int k = 0;
        for (int low = half - 2; low >= 0; low -= 2)
        {
            int high = low + half;
            float r0 = x[high] - x[low];
            float r1 = x[high + 1] - x[low + 1];
            x[high] += x[low];
            x[high + 1] += x[low + 1];
            x[low] = r1 * t[k + 1] + r0 * t[k];
            x[low + 1] = r1 * t[k] - r0 * t[k + 1];
            k += trigStep;
        }
    }

    private static void Butterfly32(Span<float> x)
    {
        float r0 = x[30] - x[14];
        float r1 = x[31] - x[15];
        x[30] += x[14];
        x[31] += x[15];
        x[14] = r0;
        x[15] = r1;

        r0 = x[28] - x[12];
        r1 = x[29] - x[13];
        x[28] += x[12];
        x[29] += x[13];
        x[12] = r0 * CosPi8 - r1 * Cos3Pi8;
        x[13] = r0 * Cos3Pi8 + r1 * CosPi8;

        r0 = x[26] - x[10];
        r1 = x[27] - x[11];
        x[26] += x[10];
        x[27] += x[11];
        x[10] = (r0 - r1) * Cos2Pi8;
        x[11] = (r0 + r1) * Cos2Pi8;

        r0 = x[24] - x[8];
        r1 = x[25] - x[9];
        x[24] += x[8];
        x[25] += x[9];
        x[8] = r0 * Cos3Pi8 - r1 * CosPi8;
        x[9] = r1 * Cos3Pi8 + r0 * CosPi8;

        r0 = x[22] - x[6];
        r1 = x[7] - x[23];
        x[22] += x[6];
        x[23] += x[7];
        x[6] = r1;
        x[7] = r0;

        r0 = x[4] - x[20];
        r1 = x[5] - x[21];
        x[20] += x[4];
        x[21] += x[5];
        x[4] = r1 * CosPi8 + r0 * Cos3Pi8;
        x[5] = r1 * Cos3Pi8 - r0 * CosPi8;

        r0 = x[2] - x[18];
        r1 = x[3] - x[19];
        x[18] += x[2];
        x[19] += x[3];
        x[2] = (r1 + r0) * Cos2Pi8;
        x[3] = (r1 - r0) * Cos2Pi8;

        r0 = x[0] - x[16];
        r1 = x[1] - x[17];
        x[16] += x[0];
        x[17] += x[1];
        x[0] = r1 * Cos3Pi8 + r0 * CosPi8;
        x[1] = r1 * CosPi8 - r0 * Cos3Pi8;

        Butterfly16(x);
        Butterfly16(x[16..]);
    }

    private static void Butterfly16(Span<float> x)
    {
        float r0 = x[1] - x[9];
        float r1 = x[0] - x[8];
        x[8] += x[0];
        x[9] += x[1];
        x[0] = (r0 + r1) * Cos2Pi8;
        x[1] = (r0 - r1) * Cos2Pi8;

        r0 = x[3] - x[11];
        r1 = x[10] - x[2];
        x[10] += x[2];
        x[11] += x[3];
        x[2] = r0;
        x[3] = r1;

        r0 = x[12] - x[4];
        r1 = x[13] - x[5];
        x[12] += x[4];
        x[13] += x[5];
        x[4] = (r0 - r1) * Cos2Pi8;
        x[5] = (r0 + r1) * Cos2Pi8;

        r0 = x[14] - x[6];
        r1 = x[15] - x[7];
        x[14] += x[6];
        x[15] += x[7];
        x[6] = r0;
        x[7] = r1;

        Butterfly8(x);
        Butterfly8(x[8..]);
    }

    private static void Butterfly8(Span<float> x)
    {
        float r0 = x[6] + x[2];
        float r1 = x[6] - x[2];
        float r2 = x[4] + x[0];
        float r3 = x[4] - x[0];
        x[6] = r0 + r2;
        x[4] = r0 - r2;

        r0 = x[5] - x[1];
        r2 = x[7] - x[3];
        x[0] = r1 + r0;
        x[2] = r1 - r0;

        r0 = x[5] + x[1];
        r1 = x[7] + x[3];
        x[3] = r2 + r3;
        x[1] = r2 - r3;
        x[7] = r1 + r0;
        x[5] = r1 - r0;
    }

    private void ReverseBits(Span<float> x)
    {
        float[] t = _trig;
        int half = _n >> 1;
        int low = 0;
        int high = half;
        int k = _n;
        for (int bit = 0; low < high; bit += 4)
        {
            int a = half + _bitReverse[bit];
            int b = half + _bitReverse[bit + 1];
            float r0 = x[a + 1] - x[b + 1];
            float r1 = x[a] + x[b];
            float r2 = r1 * t[k] + r0 * t[k + 1];
            float r3 = r1 * t[k + 1] - r0 * t[k];

            high -= 4;

            r0 = (x[a + 1] + x[b + 1]) * 0.5f;
            r1 = (x[a] - x[b]) * 0.5f;
            x[low] = r0 + r2;
            x[high + 2] = r0 - r2;
            x[low + 1] = r1 + r3;
            x[high + 3] = r3 - r1;

            a = half + _bitReverse[bit + 2];
            b = half + _bitReverse[bit + 3];
            r0 = x[a + 1] - x[b + 1];
            r1 = x[a] + x[b];
            r2 = r1 * t[k + 2] + r0 * t[k + 3];
            r3 = r1 * t[k + 3] - r0 * t[k + 2];

            r0 = (x[a + 1] + x[b + 1]) * 0.5f;
            r1 = (x[a] - x[b]) * 0.5f;
            x[low + 2] = r0 + r2;
            x[high] = r0 - r2;
            x[low + 3] = r1 + r3;
            x[high + 1] = r3 - r1;

            k += 4;
            low += 4;
        }
    }
}
