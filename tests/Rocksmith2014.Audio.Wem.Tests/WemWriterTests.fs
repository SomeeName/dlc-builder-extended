module WemWriterTests

open Expecto
open Rocksmith2014.Audio.Wem.Container
open System
open System.Collections.Generic

/// Position of the data chunk's content in a file without the chunk for the gain.
let private DataStart = 0x5E

let private setup = [| 1uy; 2uy; 3uy |]

let private uint16At (offset: int) (file: byte array) = int (BitConverter.ToUInt16(file, offset))
let private int32At (offset: int) (file: byte array) = BitConverter.ToInt32(file, offset)

/// Packets of different sizes. The first one completes no samples, every other one 1024.
let private createPackets count =
    List [ for i in 0 .. count - 1 ->
             struct (Array.create (10 + i % 7) (byte i), (if i = 0 then 0 else 1024)) ]

let private write packetCount samples =
    WemWriter.Write(setup, createPackets packetCount, samples, 48000, 0, 1f)

let private readPackets (file: byte array) =
    let rec read offset packets =
        if offset >= file.Length then
            List.rev packets
        else
            let size = uint16At offset file
            read (offset + 2 + size) ((offset, file[offset + 2 .. offset + 1 + size]) :: packets)

    read (DataStart + int32At 0x3C file) []

[<Tests>]
let wemWriterTests =
    testList "Wem Writer Tests" [
        testCase "Header has the format and the length of the sound" <| fun _ ->
            let file = WemWriter.Write(setup, createPackets 31, 30000, 48000, 24, 1f)

            Expect.equal file[..3] "RIFF"B "File is a RIFF file"
            Expect.equal file[8..15] "WAVEfmt "B "Format chunk is the first one"
            Expect.equal (uint16At 0x14 file) 0xFFFF "Format is Wwise Vorbis"
            Expect.equal (uint16At 0x16 file) 2 "Has two channels"
            Expect.equal (int32At 0x18 file) 48000 "Sample rate is 48 kHz"
            Expect.equal (uint16At 0x26 file) 24 "Valid bits are those of the source"
            Expect.equal (int32At 0x28 file) 3 "Channel mask is left and right"
            Expect.equal (int32At 0x2C file) 30000 "Length is correct"
            Expect.equal (uint16At 0x3A file) (30 * 1024 - 30000) "Number of extra samples is correct"
            Expect.equal (uint16At 0x46 file) (30 * 1024 - 30000) "Number of extra samples is repeated"
            Expect.equal (int32At 0x48 file) 16080 "Memory for the 32-bit decoder is correct"
            Expect.equal (int32At 0x4C file) 16560 "Memory for the 64-bit decoder is correct"
            // FNV-1 of the bytes 1, 2, 3
            Expect.equal (int32At 0x50 file) 0x22AE7A2B "Hash of the setup is correct"
            Expect.equal file[0x54] 8uy "Short blocks have 2^8 samples"
            Expect.equal file[0x55] 11uy "Long blocks have 2^11 samples"

        testCase "Sizes in the header match the file" <| fun _ ->
            let file = write 101 102400

            let seekSize = int32At 0x3C file
            Expect.equal (int32At 4 file) (file.Length - 8) "RIFF size is correct"
            Expect.equal file[0x56..0x59] "data"B "Data chunk follows the format"
            Expect.equal (int32At 0x5A file) (file.Length - DataStart) "Data size is correct"
            Expect.equal (int32At 0x34 file) (file.Length - DataStart - seekSize) "Audio size is correct"
            Expect.equal (int32At 0x1C file) (int32At 0x34 file * 48000 / 102400) "Average number of bytes per second is correct"
            Expect.equal (int32At 0x30 file) (2 + setup.Length) "Size of the setup is correct"
            Expect.equal (int32At 0x40 file) (seekSize + int32At 0x30 file) "Start of the audio packets is correct"
            Expect.equal (uint16At 0x44 file) 16 "Size of the largest packet is correct"

        testCase "Setup and packets are stored in order" <| fun _ ->
            let packets = write 101 102400 |> readPackets |> List.map snd

            let expected = [ for struct (data, _) in createPackets 101 -> data ]
            Expect.equal packets (setup :: expected) "Packets are unchanged"

        testCase "Seek table has an entry for every 16384 samples" <| fun _ ->
            let file = write 101 102400

            let seekSize = int32At 0x3C file
            let starts = readPackets file |> List.map fst
            let entries =
                [ for offset in DataStart .. 4 .. DataStart + seekSize - 1 ->
                    uint16At offset file, uint16At (offset + 2) file ]
            let setupStart = DataStart + seekSize
            let offsets = entries |> List.scan (fun position (_, bytes) -> position + bytes) setupStart |> List.tail

            Expect.equal (entries |> List.map fst) (List.replicate 6 16384) "Steps are correct"
            // The setup and the packet without samples come before the first 1024 samples
            Expect.equal offsets [ for i in 1..6 -> starts[1 + i * 16] ] "Entries point to the packets that complete the step"

        testCase "Short sound has no seek table" <| fun _ ->
            Expect.equal (int32At 0x3C (write 11 10000)) 0 "Seek table is empty"

        testCase "Gain of a mixed sound is stored" <| fun _ ->
            let normal = write 11 10000
            let file = WemWriter.Write(setup, createPackets 11, 10000, 48000, 0, 2.5f)

            Expect.equal (file.Length - normal.Length) 34 "File has two more chunks"
            Expect.equal (int32At 4 file) (file.Length - 8) "RIFF size is correct"
            Expect.equal file[0x56..0x59] "JUNK"B "Padding comes first"
            Expect.equal file[0x60..0x63] "akd "B "Chunk with the gain follows"
            Expect.equal (BitConverter.ToSingle(file, 0x6C)) 2.5f "Gain is correct"
            Expect.equal file[0x78..] normal[0x56..] "The rest is the same"
    ]
