using System.Buffers.Binary;

namespace Rocksmith2014.Audio.Wem;

/// <summary>Reads the samples of a wave file: whole numbers of 8 to 32 bits, or floats of 32 or 64 bits.</summary>
internal static class WavReader
{
    private const ushort Pcm = 1;
    private const ushort IeeeFloat = 3;
    private const ushort Extensible = 0xFFFE;
    private const int HeaderSize = 12;
    private const int ChunkHeaderSize = 8;

    /// <exception cref="InvalidDataException">The data is not a wave file, or in a format that cannot be read.</exception>
    public static (float[] Samples, WaveFormat Format) Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize || !file.StartsWith("RIFF"u8) || !file[8..].StartsWith("WAVE"u8))
            throw new InvalidDataException("This is not a wave file.");

        ReadOnlySpan<byte> format = default;
        ReadOnlySpan<byte> data = default;
        bool hasData = false;
        for (ReadOnlySpan<byte> rest = file[HeaderSize..]; rest.Length >= ChunkHeaderSize;)
        {
            // Programs that write to a pipe leave the size of the last chunk open, so it may be larger than the file.
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
            ReadOnlySpan<byte> content = rest[ChunkHeaderSize..];
            content = content[..(int)Math.Min(size, (uint)content.Length)];
            if (rest.StartsWith("fmt "u8))
            {
                format = content;
            }
            else if (rest.StartsWith("data"u8))
            {
                // Wwise takes the last one if there are several.
                data = content;
                hasData = true;
            }

            long next = ChunkHeaderSize + (long)size + (size & 1);
            rest = next < rest.Length ? rest[(int)next..] : default;
        }

        if (format.Length < 16)
            throw new InvalidDataException("The wave file has no format chunk.");
        if (!hasData)
            throw new InvalidDataException("The wave file has no data chunk.");

        int tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
        int frameSize = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        int validBits = 0;
        uint channelMask = 0;
        if (tag == Extensible && format.Length >= 26)
        {
            validBits = BinaryPrimitives.ReadUInt16LittleEndian(format[18..]);
            channelMask = BinaryPrimitives.ReadUInt32LittleEndian(format[20..]);
            tag = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
        }

        if (channels == 0)
            throw new InvalidDataException("The wave file has no channels.");

        int bytes = bits / 8;
        if (bytes > 0 && frameSize != bytes * channels)
            throw new InvalidDataException($"Wave files with {bits} bits in {frameSize / channels} bytes are not supported.");

        int count = bytes == 0 ? 0 : data.Length / (bytes * channels) * channels;
        var samples = new float[count];
        switch (tag, bits)
        {
            case (Pcm, 8):
                for (int i = 0; i < count; i++)
                    samples[i] = (data[i] - 128) / 128f;
                break;
            case (Pcm, 16):
                for (int i = 0; i < count; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(2 * i)..]) / 32768f;
                break;
            case (Pcm, 24):
                for (int i = 0; i < count; i++)
                    samples[i] = (data[3 * i] | data[3 * i + 1] << 8 | (sbyte)data[3 * i + 2] << 16) / 8388608f;
                break;
            case (Pcm, 32):
                for (int i = 0; i < count; i++)
                    samples[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(4 * i)..]) / 2147483648f;
                break;
            case (IeeeFloat, 32):
                for (int i = 0; i < count; i++)
                    samples[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(4 * i)..]);
                break;
            case (IeeeFloat, 64):
                for (int i = 0; i < count; i++)
                    samples[i] = (float)BinaryPrimitives.ReadDoubleLittleEndian(data[(8 * i)..]);
                break;
            default:
                throw new InvalidDataException($"Wave files with format {tag} and {bits} bits are not supported.");
        }

        return (samples, new WaveFormat(channels, sampleRate, validBits, channelMask));
    }
}
