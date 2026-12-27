namespace Rocksmith2014.Audio.Wem.Analysis;

/// <summary>
/// Finds out where libsamplerate stops. When the length after the conversion is a whole number, the library may leave out
/// the last sample. It adds the position between two samples to its place in the buffer, so a rounding error that builds
/// up in the position can end the sound too early. That depends on the place in the buffer, so the way the buffer is
/// filled is repeated here.
/// </summary>
internal sealed class ResamplerLength
{
    // Length of the buffer for the medium converter in the version Wwise uses: 2.5 * 22436 / 491 * 256.
    private const int BufferSize = 29245;

    /// <summary>Zeros the library wants behind the filter at the end of the sound.</summary>
    private const int Spare = 5;

    private readonly int _frames;
    private readonly int _reach;
    private int _loaded;
    private int _current;
    private int _end;
    private int _realEnd = -1;

    /// <param name="frames">Length of the source.</param>
    /// <param name="reach">Samples the filter needs on each side.</param>
    private ResamplerLength(int frames, int reach)
    {
        _frames = frames;
        _reach = reach;
        _current = _end = reach;
    }

    /// <param name="frames">Length of the source.</param>
    /// <param name="ratio">Rate of the result divided by the one of the source.</param>
    /// <param name="reach">Samples the filter needs on each side.</param>
    /// <param name="most">Length without rounding errors.</param>
    public static int Count(int frames, double ratio, int reach, int most) =>
        new ResamplerLength(frames, reach).Run(1 / ratio, most);

    private int Run(double step, int most)
    {
        double position = 0;
        for (int count = 0; count < most; count++)
        {
            if (_end - _current <= _reach)
            {
                Load();
                if (_end - _current <= _reach)
                    return count;
            }

            if (_realEnd >= 0 && _current + position + step > _realEnd)
                return count;

            double next = position + step;
            position = next - Math.Round(next);
            if (position < 0)
                position += 1;
            _current += (int)Math.Round(next - position);
        }

        return most;
    }

    private void Load()
    {
        if (_realEnd >= 0)
            return;

        if (_loaded > 0 && _end + _reach + 1 >= BufferSize)
            MoveToStart();

        int size = Math.Min(_frames - _loaded, Math.Max(BufferSize - _current - _reach, 0));
        _end += size;
        _loaded += size;
        if (_loaded < _frames || _end - _current >= 2 * _reach)
            return;

        if (BufferSize - _end < _reach + Spare)
            MoveToStart();
        _realEnd = _end;
        _end = Math.Min(_end + _reach + Spare, BufferSize);
    }

    private void MoveToStart()
    {
        _end += _reach - _current;
        _current = _reach;
    }
}
