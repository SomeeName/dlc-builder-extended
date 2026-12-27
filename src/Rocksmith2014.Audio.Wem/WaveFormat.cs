namespace Rocksmith2014.Audio.Wem;

/// <param name="Channels">Number of channels.</param>
/// <param name="SampleRate">Samples per second.</param>
/// <param name="ValidBits">The field of an extensible wave file, otherwise 0.</param>
/// <param name="ChannelMask">The speakers of an extensible wave file, otherwise 0.</param>
internal readonly record struct WaveFormat(int Channels, int SampleRate, int ValidBits = 0, uint ChannelMask = 0);
