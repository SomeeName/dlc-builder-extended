/// Creates wave files for the tests.
module WavFile

open System
open System.IO
open System.Text

let private chunk (id: string) (content: byte array) =
    Array.concat [ Encoding.ASCII.GetBytes id
                   BitConverter.GetBytes content.Length
                   content
                   Array.zeroCreate (content.Length % 2) ]

let private formatContent (tag: int) (channels: int) (sampleRate: int) (bits: int) =
    use stream = new MemoryStream()
    use writer = new BinaryWriter(stream)
    writer.Write(uint16 tag)
    writer.Write(uint16 channels)
    writer.Write(sampleRate)
    writer.Write(sampleRate * channels * bits / 8)
    writer.Write(uint16 (channels * bits / 8))
    writer.Write(uint16 bits)
    stream.ToArray()

let format tag channels sampleRate bits = chunk "fmt " (formatContent tag channels sampleRate bits)

/// 24-bit stereo with an unused byte after each value.
let unpackedFormat =
    let content = formatContent 1 2 48000 24
    content[12] <- 8uy
    chunk "fmt " content

let extensibleFormat channels sampleRate (bits: int) (mask: int) =
    chunk "fmt " (Array.concat [ formatContent 0xFFFE channels sampleRate bits
                                 BitConverter.GetBytes 22us
                                 BitConverter.GetBytes(uint16 bits)
                                 BitConverter.GetBytes mask
                                 Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray() ])

let data content = chunk "data" content

/// A chunk with an odd size that has nothing to do with the sound.
let list = chunk "LIST" (Encoding.ASCII.GetBytes "INFOx")

let create (chunks: byte array list) =
    chunk "RIFF" (Array.concat (Encoding.ASCII.GetBytes "WAVE" :: chunks))
