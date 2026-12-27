using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Rocksmith2014.Audio.Wem;

/// <summary>
/// The number tables of the encoder, read from an embedded resource.
/// Each table has a name (length byte + ASCII), a type letter ('f' or 'i'), a count and its 32-bit values.
/// </summary>
internal static class EncoderTables
{
    private static readonly Dictionary<string, byte[]> Tables = Load();

    public static float[] Floats(string name) => MemoryMarshal.Cast<byte, float>(Tables[name]).ToArray();

    public static int[] Ints(string name) => MemoryMarshal.Cast<byte, int>(Tables[name]).ToArray();

    private static Dictionary<string, byte[]> Load()
    {
        ReadOnlySpan<byte> data = Resources.Read("EncoderTables.bin");
        var tables = new Dictionary<string, byte[]>();
        while (!data.IsEmpty)
        {
            int nameLength = data[0];
            string name = Encoding.ASCII.GetString(data.Slice(1, nameLength));
            int size = 4 * BinaryPrimitives.ReadInt32LittleEndian(data[(nameLength + 2)..]);
            tables[name] = data.Slice(nameLength + 6, size).ToArray();
            data = data[(nameLength + 6 + size)..];
        }

        return tables;
    }
}
