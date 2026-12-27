module EncoderTests

open Expecto
open Rocksmith2014.Audio
open Rocksmith2014.Audio.Wem
open System
open System.IO
open System.Security.Cryptography

let private encode channels sampleRate frames =
    WemEncoder.Encode(ReadOnlySpan(TestSounds.create channels frames), channels, sampleRate)

/// Position of the last sample according to the last page of the file.
let private lastGranule (ogg: byte array) =
    let page = ogg.AsSpan().LastIndexOf("OggS"B.AsSpan())
    BitConverter.ToInt64(ogg, page + 6)

[<Tests>]
let encoderTests =
    testList "Wem Encoder Tests" [
        // The hashes are those of files made by Wwise 2021.1.0.7575 from the same samples,
        // with the channel mask set to 3 as DLC Builder does.
        for channels, sampleRate, frames, hash in [
            2, 48000, 1, "F64E74C143EA9D5A376742C9A18653DB5E14AD9395F425F3E98451FC7888E648"
            2, 48000, 1000, "2A11792FF47FB33C8A0D21AB070F8AB3427AE852B0AB0E9C18E0B1218E7EB6DC"
            2, 48000, 30000, "730293AE943AC7ED37E6EB3D05E7170CF9606788FA3E6D8E23FBC3FBC3F6850D"
            1, 48000, 20000, "D502EA817C45CBF5DC5F7D2F8FEC1DAFFCA657FC149DF22FB6C9F3CD2B4B4424"
            2, 44100, 30000, "28A2F238DF12C65C4055BE7D2028FD4FB357583203C99022179CD90D9C88C2D5"
            1, 44100, 20000, "CDC3D836CBCBE082CFB92DA3021174D648C3ED689BA0B517CBCD48905484E2E9"
            2, 96000, 40000, "12B0FC8797588DFD9B28D4B5CA8765F6BD87A51B58F11FE9D1F549EC295B6CDD"
            2, 88200, 40000, "46834EA0DA4C37AE9A0E40BC0DC8AA6BAA9D654C540CE33E93B6AA0CA9172D01"
            2, 32000, 20000, "89946CDC6E8381371E36127BB78A88834F439F43E4AB0967EDD98E78002DBA93"
            2, 22050, 3000, "CF2A4FC861B8F1A752ABC6FEC91594354708556C546215C04A5BB1A746E42C03"
            2, 37800, 3780, "81F4F469850740C131AD8032E9F17F305395300A5A17CB58E1AFE9AC11D4FF1A"
            2, 37800, 30000, "280925AC62606EB1BC99D0BB25084304A4DB56B09D7D8568F9EEAF06B0DFFAB6"
            3, 48000, 20000, "B01E2C42C472B6A9487F602C8D4858DAB731AAFE973B984DBB601578AAEFD3E2"
            4, 44100, 10000, "BFF380AA47138DBEA8C61F340A91359ABF9D22C2ACCBE7FCBBDD004DDB0CA555"
            6, 48000, 20000, "53C6CA23B6C62A4721CDC39C080581F3B759DC85D8592B029044C785AE0B1CA9"
            8, 48000, 20000, "1D9872AB0CEE409D12C9DAEB64F14E6B761E17451C85EEC7A6C9AA65E361208C"
        ] do
            testCase $"Result is the same as from Wwise ({channels} channels, {sampleRate} Hz, {frames} samples)" <| fun _ ->
                let file = encode channels sampleRate frames

                Expect.equal (Convert.ToHexString(SHA256.HashData file)) hash "File is identical"

        // One packet of each sound depends on the last bit of the noise offsets.
        for seed, hash in [
            1075u, "C69DDCF147334B3F3FF72F4045886E5AB1A0C92BF242A9CC693DF1232AA557EA" // quality step stored as float
            8610u, "231C3436681D4F584ABF8717C584F37D31C1D33DE9A2C661805E1E45B0C3AF64" // rounding between two bands
        ] do
            testCase $"Noise offsets have the same last bit as in Wwise (seed {seed})" <| fun _ ->
                let file = WemEncoder.Encode(ReadOnlySpan(TestSounds.createNoise seed 480000))

                Expect.equal (Convert.ToHexString(SHA256.HashData file)) hash "File is identical"

        testCase "Sound with a silent channel is the same as from Wwise" <| fun _ ->
            let sound = TestSounds.create 2 30000 |> Array.mapi (fun i x -> if i % 2 = 1 then 0s else x)
            let file = WemEncoder.Encode(ReadOnlySpan sound)

            Expect.equal (Convert.ToHexString(SHA256.HashData file)) "54B75E2441D1DD6C3A4512B066ACB2161D8B7C935C9B441B5779208C08BDAF29" "File is identical"

        testCase "Same sound gives the same file" <| fun _ ->
            Expect.equal (encode 2 44100 50000) (encode 2 44100 50000) "Files are identical"

        testCase "File can be decoded and sounds like the source" <| fun _ ->
            let frames = 60000
            let source = TestSounds.create 2 frames
            let wemPath = Path.GetFullPath "encodertest.wem"
            let oggPath = Path.ChangeExtension(wemPath, "ogg")
            let wavPath = Path.ChangeExtension(wemPath, "wav")
            [ oggPath; wavPath ] |> List.iter File.Delete
            let file = WemEncoder.Encode(ReadOnlySpan source)
            File.WriteAllBytes(wemPath, file)

            Conversion.wemToOgg wemPath
            Conversion.oggToWav oggPath wavPath

            let extraSamples = int64 (BitConverter.ToUInt16(file, 0x3A))
            Expect.equal (lastGranule (File.ReadAllBytes oggPath)) (int64 frames + extraSamples) "Length is correct"

            use reader = new NAudio.Wave.WaveFileReader(wavPath)
            let decoded = Array.zeroCreate<float32> source.Length
            let provider = NAudio.Wave.WaveExtensionMethods.ToSampleProvider reader
            Expect.equal (provider.Read(Span decoded)) decoded.Length "All samples can be read"
            let expected = source |> Array.map (fun sample -> float sample / 32768.)
            let energy = expected |> Array.sumBy (fun x -> x * x)
            let error = Array.fold2 (fun sum x (y: float32) -> sum + (x - float y) ** 2.) 0. expected decoded
            Expect.isLessThan (error / energy) 0.1 "Difference is small"
    ]
