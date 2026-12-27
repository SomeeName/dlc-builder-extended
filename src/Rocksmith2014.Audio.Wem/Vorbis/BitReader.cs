namespace Rocksmith2014.Audio.Wem.Vorbis;

/// <summary>Reads values bit by bit, lowest bit first.</summary>
internal sealed class BitReader(byte[] data, int start = 0)
{
    private long _position = 8L * start;

    public long Position => _position;

    public bool AtEnd => _position >= 8L * data.Length;

    public uint Read(int bits)
    {
        if (_position + bits > 8L * data.Length)
            throw new EndOfStreamException("The packet ended too early.");

        uint value = 0;
        for (int i = 0; i < bits; i++, _position++)
            value |= (uint)((data[_position >> 3] >> (int)(_position & 7)) & 1) << i;

        return value;
    }
}
