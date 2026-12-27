namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>The four kinds of blocks. Each has its own psychoacoustic settings.</summary>
internal enum BlockKind
{
    /// <summary>Short block with a transient in it.</summary>
    Impulse = 0,

    /// <summary>Short block next to one with a transient.</summary>
    Padding = 1,

    /// <summary>Long block with a short neighbour.</summary>
    Transition = 2,

    Long = 3,
}

/// <summary>One block of the stream.</summary>
/// <param name="Start">First sample, counted from the start of the padded buffer.</param>
internal readonly record struct Block(int Start, bool IsLong, bool PreviousIsLong, bool NextIsLong, BlockKind Kind)
{
    public const int ShortSize = 256;
    public const int LongSize = 2048;

    public int Size => SizeOf(IsLong);

    public static int SizeOf(bool isLong) => isLong ? LongSize : ShortSize;
}

/// <summary>
/// Cuts the stream into short and long blocks and extends the samples at both ends (block.c and envelope.c of libvorbis).
/// </summary>
internal sealed class BlockPlanner
{
    /// <summary>Samples put before the first one.</summary>
    public const int Lead = Block.LongSize / 2;

    private const int Tail = Block.LongSize * 3;
    private const int Step = 64;
    private const int StepsAhead = 4;
    private const int MaxStretch = 24;
    private const int FirstBatch = 4096;
    private const int LeadOrder = 16;
    private const int TailOrder = 32;

    private readonly float[][] _pcm;
    private readonly int _end;
    private readonly bool[] _marks;
    private readonly TransientDetector _detector;

    private int _stepsDone;
    private int _stretch;
    private int _cursor = Lead;
    private int _lastMark;

    private BlockPlanner(float[][] pcm, int frames)
    {
        _pcm = pcm;
        _end = Lead + frames;
        _marks = new bool[pcm[0].Length / Step + 3];
        _detector = new TransientDetector(pcm.Length);
    }

    /// <summary>Returns the extended samples and the blocks that cover them.</summary>
    public static (float[][] Pcm, List<Block> Blocks) Plan(float[][] channels)
    {
        int frames = channels[0].Length;
        float[][] pcm = [.. channels.Select(channel => AddLead(channel))];
        var planner = new BlockPlanner(pcm, frames);
        return (pcm, planner.Run());
    }

    private static float[] AddLead(float[] channel)
    {
        var buffer = new float[Lead + channel.Length + Tail];
        channel.CopyTo(buffer, Lead);

        // The first samples, backwards, predict what could have come before them.
        int batch = Math.Min(FirstBatch, channel.Length);
        if (batch > 2 * LeadOrder)
        {
            var reversed = new float[batch + Lead];
            channel.AsSpan(0, batch).CopyTo(reversed);
            reversed.AsSpan(0, batch).Reverse();
            float[] lpc = LinearPrediction.Coefficients(reversed.AsSpan(0, batch), LeadOrder);
            LinearPrediction.Predict(lpc, reversed, batch);
            reversed.AsSpan(batch).CopyTo(buffer);
            buffer.AsSpan(0, Lead).Reverse();
        }

        return buffer;
    }

    private List<Block> Run()
    {
        var blocks = new List<Block>();
        int center = Lead;
        bool previous = false;
        bool current = false;
        bool ended = false;
        while (true)
        {
            bool? next = FindNext(center, current, ended ? _pcm[0].Length : _end);
            int nextCenter = center + (Block.SizeOf(current) + Block.SizeOf(next ?? false)) / 4;
            bool enough = next is not null && nextCenter + Block.SizeOf(next.Value) / 2 <= _end;
            if (!ended && !enough)
            {
                AddTail(center - Lead);
                ended = true;
                continue;
            }

            bool last = center >= _end;
            bool nextIsLong = next ?? false;
            BlockKind kind = current
                ? (previous && nextIsLong ? BlockKind.Long : BlockKind.Transition)
                : (HasMark(center) ? BlockKind.Impulse : BlockKind.Padding);
            blocks.Add(new Block(center - Block.SizeOf(current) / 2, current, previous, nextIsLong, kind));
            if (last)
                return blocks;

            center = nextCenter;
            previous = current;
            current = next ?? false;
        }
    }

    /// <summary>Continues the sound after its end. The prediction learns from the samples not yet encoded.</summary>
    private void AddTail(int bufferStart)
    {
        int training = Math.Min(Block.LongSize, _end - bufferStart);
        if (training <= 2 * TailOrder)
            return;

        foreach (float[] buffer in _pcm)
        {
            float[] lpc = LinearPrediction.Coefficients(buffer.AsSpan(_end - training, training), TailOrder);
            LinearPrediction.Predict(lpc, buffer, _end);
        }
    }

    /// <summary>Is the next block long? Null if there are not enough samples to tell.</summary>
    private bool? FindNext(int center, bool current, int available)
    {
        Detect(available);
        int limit = (_stepsDone - 1) * Step;
        int longFits = center + Block.SizeOf(current) / 4 + Block.LongSize / 2 + Block.ShortSize / 4;
        for (int at = _cursor; at < limit; at += Step)
        {
            if (at >= longFits)
                return true;

            _cursor = at;
            if (_marks[at / Step] && at > center)
            {
                _lastMark = at;
                return false;
            }
        }

        return null;
    }

    private void Detect(int available)
    {
        int steps = available / Step - StepsAhead;
        for (; _stepsDone < steps; _stepsDone++)
        {
            int step = _stepsDone;
            _stretch = Math.Min(_stretch + 1, MaxStretch);
            int flags = 0;
            for (int channel = 0; channel < _pcm.Length; channel++)
                flags |= _detector.Analyze(channel, _pcm[channel].AsSpan(step * Step, TransientDetector.WindowSize), _stretch);

            if ((flags & TransientDetector.Attack) != 0)
            {
                _marks[step] = true;
                _marks[step + 1] = true;
                _stretch = -1;
            }

            if ((flags & TransientDetector.Release) != 0)
            {
                _marks[step] = true;
                if (step > 0)
                    _marks[step - 1] = true;
            }
        }
    }

    /// <summary>Is there a transient inside a short block?</summary>
    private bool HasMark(int center)
    {
        int begin = center - Block.ShortSize / 2;
        int end = center + Block.ShortSize / 2;
        return (_lastMark >= begin && _lastMark < end) || _marks.AsSpan(begin / Step, (end - begin) / Step).Contains(true);
    }
}
