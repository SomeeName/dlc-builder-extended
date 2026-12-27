using System.Numerics;

namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// The forward FFT for real input of libvorbis (smallft.c), for sizes that are a power of two.
/// The result is packed as re(0), re(1), im(1), re(2), im(2) ... re(n/2).
/// </summary>
internal sealed class RealFft
{
    private const float TwoPi = 6.2831855f;
    private const float HalfSqrt2 = 0.70710677f;

    private readonly int _n;
    private readonly int[] _factors;
    private readonly float[] _twiddles;
    private readonly float[] _work;

    public RealFft(int n)
    {
        _n = n;
        _work = new float[n];
        _twiddles = new float[n];

        // Factors of 4; one factor of 2, if needed, comes first.
        int bits = BitOperations.Log2((uint)n);
        var factors = new List<int>();
        if (bits % 2 == 1)
            factors.Add(2);
        for (int i = 0; i < bits / 2; i++)
            factors.Add(4);
        _factors = [.. factors];

        float step = TwoPi / n;
        int start = 0;
        int before = 1;
        foreach (int factor in _factors[..^1])
        {
            int after = before * factor;
            int length = n / after;
            for (int j = 1; j < factor; j++)
            {
                float angleStep = j * before * step;
                float index = 0;
                for (int i = 0; i + 2 < length; i += 2)
                {
                    index += 1f;
                    float angle = index * angleStep;
                    _twiddles[start + i] = (float)Math.Cos(angle);
                    _twiddles[start + i + 1] = (float)Math.Sin(angle);
                }

                start += length;
            }

            before = after;
        }
    }

    public void Forward(Span<float> data)
    {
        Span<float> from = data;
        Span<float> to = _work;
        int l2 = _n;
        int twiddle = _n - 1;
        for (int k = _factors.Length - 1; k >= 0; k--)
        {
            int factor = _factors[k];
            int l1 = l2 / factor;
            int ido = _n / l2;
            twiddle -= (factor - 1) * ido;
            ReadOnlySpan<float> w = _twiddles.AsSpan(twiddle);
            if (factor == 4)
                Radix4(ido, l1, from, to, w, w[ido..], w[(2 * ido)..]);
            else
                Radix2(ido, l1, from, to, w);

            l2 = l1;
            Span<float> swap = from;
            from = to;
            to = swap;
        }

        if (_factors.Length % 2 == 1)
            _work.AsSpan().CopyTo(data);
    }

    private static void Radix2(int ido, int l1, ReadOnlySpan<float> cc, Span<float> ch, ReadOnlySpan<float> wa1)
    {
        int t0 = l1 * ido;
        for (int k = 0, t1 = 0, t2 = t0; k < l1; k++, t1 += ido, t2 += ido)
        {
            ch[t1 << 1] = cc[t1] + cc[t2];
            ch[(t1 << 1) + (ido << 1) - 1] = cc[t1] - cc[t2];
        }

        if (ido < 2)
            return;

        for (int k = 0; k < l1; k++)
        {
            int t1 = k * ido;
            int t2 = t1 + t0;
            int down = (t1 << 1) + (ido << 1);
            for (int i = 2; i < ido; i += 2)
            {
                float tr2 = wa1[i - 2] * cc[t2 + i - 1] + wa1[i - 1] * cc[t2 + i];
                float ti2 = wa1[i - 2] * cc[t2 + i] - wa1[i - 1] * cc[t2 + i - 1];
                int up = (t1 << 1) + i;
                ch[up] = cc[t1 + i] + ti2;
                ch[down - i] = ti2 - cc[t1 + i];
                ch[up - 1] = cc[t1 + i - 1] + tr2;
                ch[down - i - 1] = cc[t1 + i - 1] - tr2;
            }
        }

        for (int k = 0; k < l1; k++)
        {
            int t1 = ido + k * (ido << 1);
            int t3 = ido - 1 + k * ido;
            ch[t1] = -cc[t3 + t0];
            ch[t1 - 1] = cc[t3];
        }
    }

    private static void Radix4(
        int ido, int l1, ReadOnlySpan<float> cc, Span<float> ch,
        ReadOnlySpan<float> wa1, ReadOnlySpan<float> wa2, ReadOnlySpan<float> wa3)
    {
        int t0 = l1 * ido;
        for (int k = 0; k < l1; k++)
        {
            int t3 = k * ido;
            float tr1 = cc[t3 + t0] + cc[t3 + 3 * t0];
            float tr2 = cc[t3] + cc[t3 + 2 * t0];
            int t5 = t3 << 2;
            ch[t5] = tr1 + tr2;
            ch[t5 + (ido << 2) - 1] = tr2 - tr1;
            t5 += ido << 1;
            ch[t5 - 1] = cc[t3] - cc[t3 + 2 * t0];
            ch[t5] = cc[t3 + 3 * t0] - cc[t3 + t0];
        }

        if (ido < 2)
            return;

        int t6 = ido << 1;
        for (int k = 0; k < l1; k++)
        {
            int t1 = k * ido;
            for (int i = 2; i < ido; i += 2)
            {
                int t2 = t1 + i;
                int t4 = (t1 << 2) + i;
                int t5 = (t1 << 2) + t6 - i;
                int t3 = t2 + t0;
                float cr2 = wa1[i - 2] * cc[t3 - 1] + wa1[i - 1] * cc[t3];
                float ci2 = wa1[i - 2] * cc[t3] - wa1[i - 1] * cc[t3 - 1];
                t3 += t0;
                float cr3 = wa2[i - 2] * cc[t3 - 1] + wa2[i - 1] * cc[t3];
                float ci3 = wa2[i - 2] * cc[t3] - wa2[i - 1] * cc[t3 - 1];
                t3 += t0;
                float cr4 = wa3[i - 2] * cc[t3 - 1] + wa3[i - 1] * cc[t3];
                float ci4 = wa3[i - 2] * cc[t3] - wa3[i - 1] * cc[t3 - 1];

                float tr1 = cr2 + cr4;
                float tr4 = cr4 - cr2;
                float ti1 = ci2 + ci4;
                float ti4 = ci2 - ci4;
                float ti2 = cc[t2] + ci3;
                float ti3 = cc[t2] - ci3;
                float tr2 = cc[t2 - 1] + cr3;
                float tr3 = cc[t2 - 1] - cr3;

                ch[t4 - 1] = tr1 + tr2;
                ch[t4] = ti1 + ti2;
                ch[t5 - 1] = tr3 - ti4;
                ch[t5] = tr4 - ti3;
                ch[t4 + t6 - 1] = ti4 + tr3;
                ch[t4 + t6] = tr4 + ti3;
                ch[t5 + t6 - 1] = tr2 - tr1;
                ch[t5 + t6] = ti1 - ti2;
            }
        }

        for (int k = 0; k < l1; k++)
        {
            int last = ido - 1 + k * ido;
            int t1 = last + t0;
            int t2 = t1 + 2 * t0;
            int t4 = ido + k * (ido << 2);
            float ti1 = -HalfSqrt2 * (cc[t1] + cc[t2]);
            float tr1 = HalfSqrt2 * (cc[t1] - cc[t2]);
            ch[t4 - 1] = tr1 + cc[last];
            ch[t4 + t6 - 1] = cc[last] - tr1;
            ch[t4] = ti1 - cc[t1 + t0];
            ch[t4 + t6] = ti1 + cc[t1 + t0];
        }
    }
}
