namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>
/// Divides the coefficients of both channels by the floor, rounds them and joins them to a magnitude and an
/// angle row (_vp_couple_quantize_normalize in psy.c of aoTuV beta 6.03).
/// </summary>
internal sealed class StereoCoupler
{
    private const int MaxPartition = 32;
    private const float PointThreshold = 2.5f;
    private const float RephaseThreshold = 0.5f;
    private const float SilentFloor = 1e-10f;

    /// <summary>How a bin of a channel may be coupled.</summary>
    private enum Mode : sbyte
    {
        /// <summary>Quiet enough to keep only the magnitude, but both channels should not have opposite phases.</summary>
        Rephase = -1,

        /// <summary>Quiet: only the magnitude is kept.</summary>
        Point = 0,

        /// <summary>Both channels are kept as they are.</summary>
        Lossless = 1,
    }

    private readonly float[][] _raw = [new float[MaxPartition], new float[MaxPartition]];
    private readonly float[][] _floor = [new float[MaxPartition], new float[MaxPartition]];
    private readonly float[][] _residue = [new float[MaxPartition], new float[MaxPartition]];
    private readonly Mode[][] _modes = [new Mode[MaxPartition], new Mode[MaxPartition]];

    public void Couple(int bins, float[][] coefficients, float[][] rises, float[][] floors, ReadOnlySpan<bool> used, int[][] output)
    {
        int partition = bins == 128 ? 8 : 32;
        int pointStart = bins / 3;
        int end = bins * 3 / 4;
        int phaseEnd = bins * 35 / 64;
        output[0].AsSpan(0, bins).Clear();
        output[1].AsSpan(0, bins).Clear();

        float lastDifference = -1f;
        for (int begin = 0; begin < end; begin += partition)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                if (used[channel])
                {
                    Quantize(channel, begin, partition, pointStart, coefficients[channel], rises[channel], floors[channel], output[channel]);
                    continue;
                }

                Array.Clear(_raw[channel]);
                Array.Clear(_residue[channel]);
                Array.Clear(_modes[channel]);
                Array.Fill(_floor[channel], SilentFloor);
            }

            if (begin < phaseEnd)
                KeepPhase(partition, ref lastDifference);

            Join(begin, partition, pointStart, output[0], output[1]);
        }
    }

    private void Quantize(
        int channel, int begin, int count, int pointStart,
        float[] coefficients, float[] rises, float[] floor, int[] output)
    {
        // Below the point start everything is lossless; the limits rise over the partition around it.
        float point = begin < pointStart ? 0f : PointThreshold;
        float rephase = begin < pointStart ? 0f : RephaseThreshold;
        bool crossing = begin < pointStart && pointStart - begin <= count;
        float pointStep = crossing ? PointThreshold / count : 0f;
        float rephaseStep = crossing ? RephaseThreshold / count : 0f;

        for (int i = 0; i < count; i++)
        {
            point += pointStep;
            rephase += rephaseStep;
            float coefficient = coefficients[begin + i];
            float floorValue = floor[begin + i];
            float residue = coefficient / floorValue;
            float energy = coefficient * coefficient;
            float size = Math.Abs(residue);

            _residue[channel][i] = residue;
            if (size >= Math.Max(point - rises[begin + i], 0f))
                _modes[channel][i] = Mode.Lossless;
            else
                _modes[channel][i] = size < rephase ? Mode.Point : Mode.Rephase;

            _raw[channel][i] = coefficient < 0f ? -energy : energy;
            _floor[channel][i] = floorValue * floorValue;
            output[begin + i] = Round(residue);
        }
    }

    /// <summary>Keeps both channels where they differ a lot in loudness or are often in opposite phase.</summary>
    private void KeepPhase(int count, ref float lastDifference)
    {
        const float ManyOpposite = 0.34f;
        const float LargeDifference = 1f;

        int opposite = 0;
        int same = 0;
        float sum = 0;
        for (int i = 0; i < count; i++)
        {
            float a = _residue[0][i];
            float b = _residue[1][i];
            if (a is >= -0.5f and < 0.5f && b is >= -0.5f and < 0.5f)
                continue;

            if (IsOpposite(i))
                opposite++;
            else
                same++;
            sum += Math.Abs(Math.Abs(a) - Math.Abs(b));
        }

        if (opposite + same == 0)
        {
            lastDifference = -1f;
            return;
        }

        float current = sum / (opposite + same);
        float difference = lastDifference > 0f ? current * 0.5f + lastDifference * 0.5f : current;
        lastDifference = current;

        bool keepAll = difference > LargeDifference;
        bool keepOpposite = (float)opposite / (opposite + same) >= ManyOpposite;
        for (int i = 0; i < count; i++)
        {
            bool canRephase = _modes[0][i] == Mode.Rephase || _modes[1][i] == Mode.Rephase;
            if (canRephase && (keepAll || (keepOpposite && IsOpposite(i))))
                _modes[0][i] = Mode.Lossless;
        }
    }

    private bool IsOpposite(int i) => (_raw[0][i] > 0f && _raw[1][i] < 0f) || (_raw[1][i] > 0f && _raw[0][i] < 0f);

    private void Join(int begin, int count, int pointStart, int[] magnitudes, int[] angles)
    {
        for (int i = 0; i < count; i++)
        {
            int bin = begin + i;
            if (_modes[0][i] == Mode.Lossless || _modes[1][i] == Mode.Lossless)
            {
                (magnitudes[bin], angles[bin]) = JoinLossless(magnitudes[bin], angles[bin]);
                continue;
            }

            float raw = JoinPoint(_raw[0][i], _raw[1][i], bin < pointStart ? 0.18f : 0.12f);
            int size = Round(MathF.Sqrt(Math.Abs(raw) / (_floor[0][i] + _floor[1][i])));
            magnitudes[bin] = raw < 0f ? -size : size;
            angles[bin] = 0;
        }
    }

    private static (int Magnitude, int Angle) JoinLossless(int a, int b)
    {
        int magnitude = Math.Abs(a) > Math.Abs(b) ? a : b;
        int angle = magnitude > 0 ? a - b : b - a;

        // Two pairs mean the same here; the encoder always uses the other one.
        return angle >= Math.Abs(magnitude) * 2 ? (-magnitude, -angle) : (magnitude, angle);
    }

    /// <summary>Joins two signed energies. Opposite signs take a part of the smaller one away.</summary>
    private static float JoinPoint(float a, float b, float opposite)
    {
        const float Loss = 0.94f;
        float sizeA = Math.Abs(a * Loss);
        float sizeB = Math.Abs(b * Loss);
        if (a > 0f)
        {
            if (b > 0f)
                return sizeA + sizeB;
            return a > -b ? sizeA - sizeB * opposite : -(sizeB - sizeA * opposite);
        }

        if (b < 0f)
            return -(sizeA + sizeB);
        return -a > b ? -(sizeA - sizeB * opposite) : sizeB - sizeA * opposite;
    }

    /// <summary>Halves go up, also below zero: -9.5 becomes -9.</summary>
    private static int Round(float value) => (int)MathF.Floor(value + 0.5f);
}
