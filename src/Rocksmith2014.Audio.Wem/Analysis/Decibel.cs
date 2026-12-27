namespace Rocksmith2014.Audio.Wem.Analysis;

internal static class Decibel
{
    /// <summary>libvorbis' quick conversion to dB, which uses the bits of the float as its logarithm.</summary>
    public static float From(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value) & 0x7FFFFFFF;
        return bits * 7.17711438e-7f - 764.6161886f;
    }
}
