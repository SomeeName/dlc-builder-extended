using System.Buffers.Binary;
using System.Text;

namespace Rocksmith2014.Audio.Wem.Container;

/// <summary>Puts the packets into a RIFF file the way Wwise 2021 does.</summary>
internal static class WemWriter
{
    private const ushort WwiseVorbisFormat = 0xFFFF;
    private const int FormatSize = 0x42;
    private const ushort ExtraSize = 0x30;
    private const int PaddingSize = 2;
    private const int GainSize = 16;

    /// <summary>
    /// Channel mask for left and right. Wwise 2021 writes 0x3102 here, which the older runtime in Rocksmith 2014
    /// does not understand.
    /// </summary>
    private const uint StereoMask = 3;

    /// <summary>Samples between two entries of the seek table.</summary>
    private const int SeekStep = 16384;

    // Memory the decoder needs for this setup, for the 32-bit and the 64-bit runtime.
    private const uint DecoderMemory32 = 16080;
    private const uint DecoderMemory64 = 16560;

    private const byte ShortBlockExponent = 8;
    private const byte LongBlockExponent = 11;

    /// <param name="setup">The setup packet.</param>
    /// <param name="packets">The audio packets with the number of samples each one completes.</param>
    /// <param name="samples">Length of the sound.</param>
    /// <param name="sampleRate">Samples per second.</param>
    /// <param name="validBits">The field of the same name in the source. Wwise copies it.</param>
    /// <param name="reduction">What the sum was divided by when more than two channels were mixed, otherwise 1.</param>
    public static byte[] Write(byte[] setup, List<(byte[] Data, int Samples)> packets, int samples, int sampleRate, int validBits, float reduction)
    {
        var audio = new MemoryStream();
        var seekTable = new MemoryStream();
        WritePacket(audio, setup);
        int audioStart = (int)audio.Length;

        int decoded = 0;
        int largest = 0;
        int lastSamples = 0;
        long lastOffset = 0;
        foreach ((byte[] data, int count) in packets)
        {
            decoded += count;
            if (decoded - lastSamples >= SeekStep)
            {
                WriteUInt16(seekTable, decoded - lastSamples);
                WriteUInt16(seekTable, checked((int)(audio.Length - lastOffset)));
                lastSamples = decoded;
                lastOffset = audio.Length;
            }

            WritePacket(audio, data);
            largest = Math.Max(largest, data.Length);
        }

        int seekSize = (int)seekTable.Length;
        int audioSize = (int)audio.Length;
        int extraSamples = decoded - samples;

        // Wwise stores by how much it lowered a mixed sound.
        bool hasGain = reduction != 1f;
        int gainSize = hasGain ? 8 + PaddingSize + 8 + GainSize : 0;

        var file = new MemoryStream();
        using var writer = new BinaryWriter(file, Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(4 + 8 + FormatSize + gainSize + 8 + seekSize + audioSize);
        writer.Write("WAVEfmt "u8);
        writer.Write(FormatSize);
        writer.Write(WwiseVorbisFormat);
        writer.Write((ushort)2);
        writer.Write(sampleRate);
        writer.Write((uint)((long)audioSize * sampleRate / samples));
        writer.Write(0); // block align and bits per sample
        writer.Write(ExtraSize);
        writer.Write((ushort)validBits);
        writer.Write(StereoMask);
        writer.Write(samples);
        writer.Write(audioStart);
        writer.Write(audioSize);
        writer.Write((ushort)0);
        writer.Write((ushort)extraSamples);
        writer.Write(seekSize);
        writer.Write(seekSize + audioStart);
        writer.Write(checked((ushort)largest));
        writer.Write((ushort)extraSamples);
        writer.Write(DecoderMemory32);
        writer.Write(DecoderMemory64);
        writer.Write(Hash(setup));
        writer.Write(ShortBlockExponent);
        writer.Write(LongBlockExponent);
        if (hasGain)
        {
            writer.Write("JUNK"u8);
            writer.Write(PaddingSize);
            writer.Write((ushort)0);
            writer.Write("akd "u8);
            writer.Write(GainSize);
            writer.Write(1f);
            writer.Write(reduction);
            writer.Write(0L);
        }

        writer.Write("data"u8);
        writer.Write(seekSize + audioSize);
        writer.Write(seekTable.ToArray());
        writer.Write(audio.ToArray());
        return file.ToArray();
    }

    private static void WritePacket(MemoryStream stream, byte[] data)
    {
        WriteUInt16(stream, data.Length);
        stream.Write(data);
    }

    private static void WriteUInt16(MemoryStream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)value));
        stream.Write(bytes);
    }

    /// <summary>32-bit FNV-1.</summary>
    private static uint Hash(byte[] data)
    {
        uint hash = 2166136261;
        foreach (byte b in data)
            hash = unchecked(hash * 16777619) ^ b;

        return hash;
    }
}
