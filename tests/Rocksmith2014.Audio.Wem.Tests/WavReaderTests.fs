module WavReaderTests

open Expecto
open Rocksmith2014.Audio.Wem
open System
open System.IO

let private samples = [| 0s; 1s; -1s; 1000s; -20000s; 32767s; Int16.MinValue; 16384s |]
let private expected = samples |> Array.map (fun x -> float32 x / 32768f)
let private data = WavFile.data (samples |> Array.collect (fun (x: int16) -> BitConverter.GetBytes x))
let private pcm16 = WavFile.format 1 2 48000 16

let private read (file: byte array) =
    let struct (samples, format) = WavReader.Read(ReadOnlySpan file)
    samples, format

let private convert tag bits (toBytes: int16 -> byte array) =
    WavFile.create [ WavFile.format tag 2 48000 bits; WavFile.data (Array.collect toBytes samples) ]

[<Tests>]
let wavReaderTests =
    testList "Wav Reader Tests" [
        for name, file in [
            "16-bit", WavFile.create [ pcm16; data ]
            "24-bit", convert 1 24 (fun x -> (BitConverter.GetBytes(int x <<< 8))[..2])
            "32-bit", convert 1 32 (fun x -> BitConverter.GetBytes(int x <<< 16))
            "32-bit float", convert 3 32 (fun x -> BitConverter.GetBytes(float32 x / 32768f))
            "64-bit float", convert 3 64 (fun x -> BitConverter.GetBytes(float x / 32768.))
            "chunks around the sound", WavFile.create [ WavFile.list; pcm16; data; WavFile.list ]
            "format after the sound", WavFile.create [ data; pcm16 ]
            "two sounds", WavFile.create [ pcm16; WavFile.data [| 1uy; 2uy; 3uy; 4uy |]; data ]
        ] do
            testCase $"Wave file can be read: {name}" <| fun _ ->
                let result, format = read file

                Expect.equal result expected "Samples are correct"
                Expect.equal format (WaveFormat(2, 48000)) "Format is correct"

        testCase "8-bit samples have no sign" <| fun _ ->
            let result, format = read (WavFile.create [ WavFile.format 1 1 22050 8; WavFile.data [| 0uy; 128uy; 192uy |] ])

            Expect.equal result [| -1f; 0f; 0.5f |] "Samples are correct"
            Expect.equal format (WaveFormat(1, 22050)) "Format is correct"

        testCase "Extensible wave file can be read" <| fun _ ->
            let result, format = read (WavFile.create [ WavFile.extensibleFormat 4 48000 16 0x33; data ])

            Expect.equal result expected "Samples are correct"
            Expect.equal format (WaveFormat(4, 48000, 16, 0x33u)) "Format has the valid bits and the speakers"

        testCase "Wave file with an open size can be read" <| fun _ ->
            let file = WavFile.create [ pcm16; data ]
            // The size of the data chunk
            Array.fill file 40 4 0xFFuy

            Expect.equal (fst (read file)) expected "Samples are correct"

        testCase "Incomplete samples at the end are left out" <| fun _ ->
            let file = WavFile.create [ pcm16; WavFile.data [| 0uy; 64uy; 0uy; 64uy; 1uy; 1uy; 1uy |] ]

            Expect.equal (fst (read file)) [| 0.5f; 0.5f |] "Only the complete pair is read"

        for name, file in [
            "empty", Array.empty
            "not a wave file", Array.create 100 1uy
            "no sound", WavFile.create [ pcm16 ]
            "no format", WavFile.create [ data ]
            "no channels", WavFile.create [ WavFile.format 1 0 48000 16; data ]
            "24 bits in 4 bytes", WavFile.create [ WavFile.unpackedFormat; data ]
            "unknown format", WavFile.create [ WavFile.format 2 2 48000 4; data ]
        ] do
            testCase $"File that cannot be read throws an exception: {name}" <| fun _ ->
                Expect.throwsT<InvalidDataException> (fun () -> read file |> ignore) "Exception is thrown"
    ]
