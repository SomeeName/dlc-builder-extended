namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>Writes values bit by bit, lowest bit first, as Vorbis does.</summary>
internal sealed class BitWriter
{
    private readonly List<byte> _bytes = new(1024);
    private ulong _pending;
    private int _pendingBits;

    public void Write(uint value, int bits)
    {
        _pending |= (value & ((1UL << bits) - 1)) << _pendingBits;
        _pendingBits += bits;
        while (_pendingBits >= 8)
        {
            _bytes.Add((byte)_pending);
            _pending >>= 8;
            _pendingBits -= 8;
        }
    }

    /// <summary>Returns the bytes written so far, the last one filled up with zero bits, and starts over.</summary>
    public byte[] Finish()
    {
        if (_pendingBits > 0)
            _bytes.Add((byte)_pending);

        byte[] result = [.. _bytes];
        _bytes.Clear();
        _pending = 0;
        _pendingBits = 0;
        return result;
    }
}
