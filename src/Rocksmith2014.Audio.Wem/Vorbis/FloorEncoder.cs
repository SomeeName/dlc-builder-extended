namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>
/// Describes the mask of a block as a line through a few posts and writes it (floor1.c of libvorbis).
/// </summary>
internal sealed class FloorEncoder
{
    private const int Unused = 0x8000;
    private const int ValueMask = 0x7FFF;
    private const int NotFitted = -200;
    private const int HighestValue = 1023;

    // Limits for the distance between the line and the mask, in steps of 0.137 dB.
    private const float MaxOver = 60f;
    private const float MaxUnder = 30f;
    private const float MaxError = 500f;

    /// <summary>Bins this much (dB) below the mask count less.</summary>
    private const float Attenuation = 18f;

    private static readonly int[] Ranges = [0, 256, 128, 86, 64];

    private readonly FloorSetup _setup;
    private readonly Codebook[] _books;
    private readonly int _bins;
    private readonly float _weight;
    private readonly int[] _posts;

    /// <summary>Post numbers ordered by position, and the reverse.</summary>
    private readonly int[] _order;
    private readonly int[] _rank;

    /// <summary>The closest earlier posts to the left and right of each post.</summary>
    private readonly int[] _lowNeighbor;
    private readonly int[] _highNeighbor;

    private struct Sums
    {
        public int X0, X1;
        public long Xa, Ya, X2a, Xya, Na;
        public long Xb, Yb, X2b, Xyb, Nb;
    }

    public FloorEncoder(FloorSetup setup, Codebook[] books, int bins, bool isLong)
    {
        _setup = setup;
        _books = books;
        _bins = bins;
        _weight = isLong ? 3f : 1f;
        _posts = setup.Posts;
        _order = [.. Enumerable.Range(0, _posts.Length).OrderBy(i => _posts[i])];
        _rank = new int[_posts.Length];
        for (int i = 0; i < _order.Length; i++)
            _rank[_order[i]] = i;

        _lowNeighbor = new int[_posts.Length];
        _highNeighbor = new int[_posts.Length];
        for (int i = 2; i < _posts.Length; i++)
        {
            IEnumerable<int> earlier = Enumerable.Range(0, i);
            _lowNeighbor[i] = earlier.Where(j => _posts[j] < _posts[i]).MaxBy(j => _posts[j]);
            _highNeighbor[i] = earlier.Where(j => _posts[j] > _posts[i]).MinBy(j => _posts[j]);
        }
    }

    /// <summary>Finds the post values. Null if nothing in the block can be heard.</summary>
    public int[]? Fit(ReadOnlySpan<float> mask, ReadOnlySpan<float> levels)
    {
        int count = _posts.Length;
        var sums = new Sums[count - 1];
        long loudBins = 0;
        for (int i = 0; i < sums.Length; i++)
        {
            sums[i] = AddUp(mask, levels, _posts[_order[i]], _posts[_order[i + 1]]);
            loudBins += sums[i].Na;
        }

        if (loudBins == 0)
            return null;

        Span<int> fitA = stackalloc int[count];
        Span<int> fitB = stackalloc int[count];
        Span<int> low = stackalloc int[count];
        Span<int> high = stackalloc int[count];
        Span<int> checkedWith = stackalloc int[count];
        fitA.Fill(NotFitted);
        fitB.Fill(NotFitted);
        low.Clear();
        high.Fill(1);
        checkedWith.Fill(-1);

        FitLine(sums, out int y0, out int y1);
        fitA[0] = fitB[0] = y0;
        fitA[1] = fitB[1] = y1;

        for (int i = 2; i < count; i++)
        {
            int rank = _rank[i];
            int ln = low[rank];
            int hn = high[rank];
            if (checkedWith[ln] == hn)
                continue;

            checkedWith[ln] = hn;
            int lowRank = _rank[ln];
            int highRank = _rank[hn];
            int ly = Join(fitA[ln], fitB[ln]);
            int hy = Join(fitA[hn], fitB[hn]);
            if (!NeedsPost(_posts[ln], _posts[hn], ly, hy, mask, levels))
                continue;

            bool emptyLeft = !FitLine(sums.AsSpan(lowRank, rank - lowRank), out int ly0, out int ly1);
            bool emptyRight = !FitLine(sums.AsSpan(rank, highRank - rank), out int hy0, out int hy1);
            if (emptyLeft && emptyRight)
                continue;

            if (emptyLeft)
            {
                ly0 = ly;
                ly1 = hy0;
            }

            if (emptyRight)
            {
                hy0 = ly1;
                hy1 = hy;
            }

            fitB[ln] = ly0;
            if (ln == 0)
                fitA[ln] = ly0;
            fitA[i] = ly1;
            fitB[i] = hy0;
            fitA[hn] = hy1;
            if (hn == 1)
                fitB[hn] = hy1;

            if (ly1 >= 0 || hy0 >= 0)
            {
                for (int j = rank - 1; j >= 0 && high[j] == hn; j--)
                    high[j] = i;
                for (int j = rank + 1; j < count && low[j] == ln; j++)
                    low[j] = i;
            }
        }

        var output = new int[count];
        output[0] = Join(fitA[0], fitB[0]);
        output[1] = Join(fitA[1], fitB[1]);
        for (int i = 2; i < count; i++)
        {
            int predicted = PointOnLine(output, i);
            int fitted = Join(fitA[i], fitB[i]);
            output[i] = fitted >= 0 && fitted != predicted ? fitted : predicted | Unused;
        }

        return output;
    }

    /// <summary>Writes the posts and draws the curve through them, one factor per bin.</summary>
    public void Write(BitWriter writer, int[]? fitted, Span<float> curve)
    {
        if (fitted is null)
        {
            writer.Write(0, 1);
            curve[.._bins].Clear();
            return;
        }

        int multiplier = _setup.Multiplier;
        int range = Ranges[multiplier];
        int[] posts = [.. fitted.Select(post => Quantize(post & ValueMask, multiplier) | (post & Unused))];
        int[] values = Wrap(posts, range);

        writer.Write(1, 1);
        int endBits = Codebook.BitCount(range - 1);
        writer.Write((uint)values[0], endBits);
        writer.Write((uint)values[1], endBits);
        WriteValues(writer, values.AsSpan(2));
        Draw(posts, curve[.._bins]);
    }

    private static int Quantize(int value, int multiplier) => multiplier switch
    {
        1 => value >> 2,
        2 => value >> 3,
        3 => value / 12,
        _ => value >> 4,
    };

    private Sums AddUp(ReadOnlySpan<float> mask, ReadOnlySpan<float> levels, int x0, int x1)
    {
        var sums = new Sums { X0 = x0, X1 = x1 };
        int end = Math.Min(x1, _bins - 1);
        for (int x = x0; x <= end; x++)
        {
            int y = ToSteps(mask[x]);
            if (y == 0)
                continue;

            if (levels[x] + Attenuation >= mask[x])
            {
                sums.Xa += x;
                sums.Ya += y;
                sums.X2a += (long)x * x;
                sums.Xya += (long)x * y;
                sums.Na++;
            }
            else
            {
                sums.Xb += x;
                sums.Yb += y;
                sums.X2b += (long)x * x;
                sums.Xyb += (long)x * y;
                sums.Nb++;
            }
        }

        return sums;
    }

    private bool FitLine(ReadOnlySpan<Sums> parts, out int y0, out int y1)
    {
        double xb = 0, yb = 0, x2b = 0, xyb = 0, bn = 0;
        foreach (ref readonly Sums part in parts)
        {
            double weight = (part.Nb + part.Na) * _weight / (part.Na + 1) + 1.0;
            xb += part.Xb + part.Xa * weight;
            yb += part.Yb + part.Ya * weight;
            x2b += part.X2b + part.X2a * weight;
            xyb += part.Xyb + part.Xya * weight;
            bn += part.Nb + part.Na * weight;
        }

        y0 = 0;
        y1 = 0;
        double denominator = bn * x2b - xb * xb;
        if (denominator <= 0.0)
            return false;

        double a = (yb * x2b - xyb * xb) / denominator;
        double b = (bn * xyb - xb * yb) / denominator;
        y0 = Math.Clamp((int)Math.Floor(a + b * parts[0].X0 + 0.5), 0, HighestValue);
        y1 = Math.Clamp((int)Math.Floor(a + b * parts[^1].X1 + 0.5), 0, HighestValue);
        return true;
    }

    /// <summary>Is the straight line between two posts too far from the mask?</summary>
    private static bool NeedsPost(int x0, int x1, int y0, int y1, ReadOnlySpan<float> mask, ReadOnlySpan<float> levels)
    {
        int dy = y1 - y0;
        int adx = x1 - x0;
        int step = dy / adx;
        int bigStep = dy < 0 ? step - 1 : step + 1;
        int rest = Math.Abs(dy) - Math.Abs(step * adx);
        int y = y0;
        int error = 0;
        int squares = 0;
        int count = 0;
        for (int x = x0; ; )
        {
            int value = ToSteps(mask[x]);
            squares += (y - value) * (y - value);
            count++;
            if (levels[x] + Attenuation >= mask[x]
                && (value != 0 || x == x0)
                && (y + MaxOver < value || y - MaxUnder > value))
            {
                return true;
            }

            if (++x >= x1)
                break;

            error += rest;
            if (error >= adx)
            {
                error -= adx;
                y += bigStep;
            }
            else
            {
                y += step;
            }
        }

        if (MaxOver * MaxOver / count > MaxError || MaxUnder * MaxUnder / count > MaxError)
            return false;

        return squares / count > MaxError;
    }

    private static int ToSteps(float level) => Math.Clamp((int)(level * 7.3142857f + 1023.5f), 0, HighestValue);

    private static int Join(int a, int b)
    {
        if (a < 0)
            return b;
        if (b < 0)
            return a;
        return (a + b) >> 1;
    }

    /// <summary>The value at a post if it lies on the line between its neighbours.</summary>
    private int PointOnLine(int[] values, int post)
    {
        int low = _lowNeighbor[post];
        int high = _highNeighbor[post];
        int y0 = values[low] & ValueMask;
        int dy = (values[high] & ValueMask) - y0;
        int offset = Math.Abs(dy) * (_posts[post] - _posts[low]) / (_posts[high] - _posts[low]);
        return dy < 0 ? y0 - offset : y0 + offset;
    }

    /// <summary>Turns the posts into distances from the line between their neighbours, folded to positive numbers.</summary>
    private int[] Wrap(int[] posts, int range)
    {
        var values = new int[posts.Length];
        values[0] = posts[0];
        values[1] = posts[1];
        for (int i = 2; i < posts.Length; i++)
        {
            int predicted = PointOnLine(posts, i);
            if ((posts[i] & Unused) != 0 || posts[i] == predicted)
            {
                posts[i] = predicted | Unused;
                continue;
            }

            int headroom = Math.Min(range - predicted, predicted);
            int distance = posts[i] - predicted;
            if (distance < 0)
                values[i] = distance < -headroom ? headroom - distance - 1 : -1 - (distance << 1);
            else
                values[i] = distance >= headroom ? distance + headroom : distance << 1;

            posts[_lowNeighbor[i]] &= ValueMask;
            posts[_highNeighbor[i]] &= ValueMask;
        }

        return values;
    }

    private void WriteValues(BitWriter writer, ReadOnlySpan<int> values)
    {
        Span<int> subclasses = stackalloc int[8];
        foreach (int partition in _setup.PartitionClasses)
        {
            int dimensions = _setup.ClassDimensions[partition];
            int subclassBits = _setup.ClassSubclassBits[partition];
            int[] books = _setup.SubclassBooks[partition];
            subclasses.Clear();
            if (subclassBits > 0)
            {
                int master = 0;
                for (int k = 0; k < dimensions; k++)
                {
                    for (int s = 0; s < books.Length; s++)
                    {
                        if (values[k] < (books[s] < 0 ? 1 : _books[books[s]].Entries))
                        {
                            subclasses[k] = s;
                            break;
                        }
                    }

                    master |= subclasses[k] << (k * subclassBits);
                }

                _books[_setup.ClassMasterBooks[partition]].Encode(writer, master);
            }

            for (int k = 0; k < dimensions; k++)
            {
                int book = books[subclasses[k]];
                if (book >= 0 && values[k] < _books[book].Entries)
                    _books[book].Encode(writer, values[k]);
            }

            values = values[dimensions..];
        }
    }

    /// <summary>
    /// The decoder draws the lines between the posts in whole steps of 0.55 dB. Wwise 2021 divides by the exact
    /// lines instead.
    /// </summary>
    private void Draw(int[] posts, Span<float> curve)
    {
        int x0 = 0;
        int y0 = posts[0] * _setup.Multiplier;
        foreach (int post in _order.AsSpan(1))
        {
            if ((posts[post] & Unused) != 0)
                continue;

            int x1 = _posts[post];
            int y1 = posts[post] * _setup.Multiplier;
            DrawLine(x0, x1, y0, y1, curve);
            x0 = x1;
            y0 = y1;
        }

        if (x0 < curve.Length)
            DrawLine(x0, curve.Length, y0, y0, curve);
    }

    /// <summary>
    /// Wwise calculates the factor with a quick power of two that is off by up to 0.0025 %: the "vfastpow2" of
    /// Paul Mineiro's fastapprox, 2^p = bits(p + Offset + Numerator / (Pole - z) - Slope * z) with z = p - trunc(p) + 1.
    /// The error is visible in the rounded values, so it has to be the same here. The last bits depend on the order of
    /// the calculation. The part that grows with x, the part of the whole octaves and the fraction are separate, and
    /// only the values that are cast to float below are rounded.
    /// </summary>
    private static void DrawLine(int x0, int x1, int y0, int y1, Span<float> curve)
    {
        const double PowersOfTwoPerStep = 140.0 / 256 / 20 * 3.3219280948873623; // 140 dB in 256 steps
        const double Offset = 121.2740838;
        const double Numerator = 27.7280233;
        const double Pole = 4.84252568;
        const double Slope = 1.49012907;
        const double SumPerStep = PowersOfTwoPerStep * (1 - Slope);
        const double PolePerStep = PowersOfTwoPerStep / Numerator;
        const int Top = 255;

        float step = (float)(y1 - y0) / (x1 - x0);
        float sumStep = (float)(step * SumPerStep);
        float poleStep = (float)(step * PolePerStep);
        float sumStart = (float)((y0 - Top) * SumPerStep + Offset - Slope);
        float poleStart = (float)((Top - y0) * PolePerStep + (Pole - 1) / Numerator);
        double exactStep = (y1 - y0) / (double)(x1 - x0);

        for (int x = x0; x < Math.Min(x1, curve.Length); x++)
        {
            int distance = x - x0;
            double octave = Math.Truncate((y0 - Top + exactStep * distance) * PowersOfTwoPerStep);
            float line = sumStart + (float)(distance * sumStep);
            double pole = (double)poleStart - (float)(distance * poleStep) + octave / Numerator;
            float sum = (float)(line + Slope * octave + 1 / pole);
            curve[x] = BitConverter.Int32BitsToSingle((int)(sum * (1 << 23)));
        }
    }
}
