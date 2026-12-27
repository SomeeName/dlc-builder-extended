module InputTests

open Expecto
open Rocksmith2014.Audio.Wem
open System

let private samples = TestSounds.create 2 5000
let private expected = WemEncoder.Encode(ReadOnlySpan samples)

let private encodeWav (file: byte array) = WemEncoder.EncodeWav(ReadOnlySpan file)
let private encodeFloats (values: float32 array) channels rate = WemEncoder.Encode(ReadOnlySpan values, channels, rate)
let private data = WavFile.data (Array.collect (fun (x: int16) -> BitConverter.GetBytes x) samples)

[<Tests>]
let inputTests =
    testList "Wem Input Tests" [
        testCase "Wave file gives the same result as its samples" <| fun _ ->
            let file = encodeWav (WavFile.create [ WavFile.format 1 2 48000 16; data ])

            Expect.equal file expected "Files are identical"

        testCase "Valid bits of an extensible wave file are copied" <| fun _ ->
            let file = encodeWav (WavFile.create [ WavFile.extensibleFormat 2 48000 16 0x3; data ])

            Expect.equal (BitConverter.ToUInt16(file, 0x26)) 16us "Field has the value of the source"
            Expect.equal file[0x28..] expected[0x28..] "The rest is the same as from the samples"

        testCase "Speakers of an extensible wave file decide how it is mixed" <| fun _ ->
            let encodeWithMask mask =
                let format = WavFile.extensibleFormat 4 48000 16 mask
                encodeWav (WavFile.create [ format; data ])

            Expect.equal (encodeWithMask 0x33) (encodeWithMask 0x603) "Speakers behind and at the side are the same"
            Expect.notEqual (encodeWithMask 0x33) (encodeWithMask 0x107) "One in the middle is different"

        testCase "Sounds that cannot be encoded throw an exception" <| fun _ ->
            let sound = Array.zeroCreate<float32> 600

            for values, channels, rate in [ Array.empty, 2, 48000
                                            [| 0.5f; 0.5f |], 2, 192000
                                            sound[..598], 2, 48000
                                            sound, 0, 48000
                                            sound, 10, 48000
                                            sound, 2, 7999
                                            sound, 2, 192001
                                            [| 0f; nanf |], 2, 48000
                                            [| 0f; infinityf |], 2, 48000 ] do
                Expect.throwsT<ArgumentException> (fun () -> encodeFloats values channels rate |> ignore) "Exception is thrown"

        testCase "Too loud samples are limited" <| fun _ ->
            let file = encodeFloats (samples |> Array.map (fun x -> float32 x)) 2 48000

            Expect.equal (BitConverter.ToInt32(file, 0x2C)) 5000 "Length is correct"

        testCase "One sample is enough" <| fun _ ->
            let file = encodeFloats [| 0.5f; -0.5f |] 2 48000

            Expect.equal (BitConverter.ToInt32(file, 0x2C)) 1 "Length is correct"
    ]
