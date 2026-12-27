module StereoMixerTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

let private half = MathF.Sqrt 0.5f

/// Mixes one frame that is silent except for one channel. The filter for the constant part doesn't change the first frame.
let private mixSingle (mixer: StereoMixer) channels channel =
    let frame = Array.init channels (fun i -> if i = channel then 1f else 0f)
    let result = mixer.Mix(ReadOnlySpan frame, 48000)
    result[0][0], result[1][0]

let private expectFactors channels mask expected =
    let mixer = StereoMixer(channels, mask)

    expected
    |> List.iteri (fun channel (left: float32, right: float32) ->
        let actualLeft, actualRight = mixSingle mixer channels channel
        Expect.floatClose Accuracy.medium (float (actualLeft * mixer.Reduction)) (float left) $"Left is correct for channel {channel}"
        Expect.floatClose Accuracy.medium (float (actualRight * mixer.Reduction)) (float right) $"Right is correct for channel {channel}")

[<Tests>]
let stereoMixerTests =
    testList "Stereo Mixer Tests" [
        testCase "Stereo is not changed" <| fun _ ->
            expectFactors 2 0u [ 1f, 0f; 0f, 1f ]
            Expect.equal (StereoMixer(2, 0u).Reduction) 1f "Sound is not reduced"

        testCase "Mono is on both sides with -3 dB" <| fun _ ->
            expectFactors 1 0u [ half, half ]
            Expect.equal (StereoMixer(1, 0u).Reduction) 1f "Sound is not reduced"

        testCase "5.1 is mixed without the subwoofer" <| fun _ ->
            expectFactors 6 0x3Fu [ 1f, 0f; 0f, 1f; half, half; 0f, 0f; half, 0f; 0f, half ]

        testCase "7.1 can have two more speakers in front" <| fun _ ->
            expectFactors 8 0xFFu [ 1f, 0f; 0f, 1f; half, half; 0f, 0f; half, 0f; 0f, half; half, 0f; 0f, half ]

        testCase "Speakers behind and at the side are the same" <| fun _ ->
            let expected = [ 1f, 0f; 0f, 1f; half, 0f; 0f, half ]

            expectFactors 4 0x33u expected
            expectFactors 4 0x603u expected

        for name, mask in [ "no speakers", 0u; "wrong number of speakers", 0x3u; "no front speakers", 0x630u ] do
            testCase $"Usual speakers are assumed for a file with {name}" <| fun _ ->
                expectFactors 4 mask [ 1f, 0f; 0f, 1f; half, 0f; 0f, half ]

        testCase "Mixed sound cannot become too loud" <| fun _ ->
            for channels in 4 .. StereoMixer.MostChannels do
                let mixer = StereoMixer(channels, 0u)
                let result = mixer.Mix(ReadOnlySpan(Array.create channels 1f), 48000)

                Expect.isGreaterThan mixer.Reduction 1f "Sound is reduced"
                Expect.floatClose Accuracy.medium (float (result[0][0])) 1. "Left is as loud as possible"
                Expect.floatClose Accuracy.medium (float (result[1][0])) 1. "Right is as loud as possible"
    ]

[<Tests>]
let inputFilterTests =
    testList "Input Filter Tests" [
        testCase "Constant part is removed" <| fun _ ->
            let output = InputFilter.RemoveDc(ReadOnlySpan(Array.create 48000 0.5f), 48000)

            Expect.equal output[0] 0.5f "First sample is not changed"
            Expect.isLessThan (abs (output[47999])) 1e-4f "Nothing is left after a second"

        testCase "Audible sound is kept" <| fun _ ->
            let input = Array.init 4800 (fun i -> MathF.Sin(float32 i * MathF.Tau / 48f))
            let output = InputFilter.RemoveDc(ReadOnlySpan input, 48000)

            Array.iter2 (fun x y -> Expect.isLessThan (abs (x - y)) 0.05f "Difference is small") input output

        testCase "Samples are rounded to 16 bits and limited" <| fun _ ->
            let samples = [| 0f; 0.5f; -0.5f; 1f; 2f; -1f; -2f |]
            InputFilter.RoundTo16Bits(Span samples)

            let expected = [| 0; 16384; -16384; 32767; 32767; -32767; -32768 |] |> Array.map (fun x -> float32 x / 32768f)
            Expect.equal samples expected "Samples are correct"
    ]
