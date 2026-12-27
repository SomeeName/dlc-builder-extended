module ResamplerTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

let private TargetRate = 48000
let private Rates = [ 22050; 32000; 37800; 44100; 88200; 96000 ]

/// A tone with 1000 Hz.
let private createTone rate frames =
    Array.init frames (fun i -> float32 (0.5 * Math.Sin(2. * Math.PI * 1000. * float i / float rate)))

let private convert (left: float32 array) (right: float32 array) rate =
    let struct (left, right) = Resampler.Convert(left, right, rate, TargetRate)
    left, right

[<Tests>]
let resamplerTests =
    testList "Resampler Tests" [
        for rate in Rates do
            testCase $"Tone is the same after conversion from {rate} Hz" <| fun _ ->
                let result, _ = let tone = createTone rate rate in convert tone tone rate

                let expected = createTone TargetRate result.Length
                // The sound starts and ends suddenly, so the filter changes some samples there
                for i in 500 .. result.Length - 500 do
                    Expect.isLessThan (abs (result[i] - expected[i])) 1e-3f $"Sample {i} is correct"

        testCase "Tone that is too high for the new rate is removed" <| fun _ ->
            let tone = Array.init 96000 (fun i -> float32 (0.5 * Math.Sin(2. * Math.PI * 30000. * float i / 96000.)))
            let result, _ = convert tone tone 96000

            Expect.all result[500 .. result.Length - 500] (fun x -> abs x < 1e-3f) "Only silence is left"

        testCase "Channels are kept apart" <| fun _ ->
            let tone = createTone 44100 4410
            let left, right = convert tone (Array.zeroCreate tone.Length) 44100

            Expect.exists left (fun x -> x > 0.4f) "Left has the tone"
            Expect.all right (fun x -> x = 0f) "Right is silent"

        for rate, frames, expected in [
            48000, 100000, 100000
            44100, 44100, 48000
            44100, 50000, 54421
            96000, 100001, 50000
            // Wwise stops one sample early here, but not in every such case
            37800, 1260, 1600
            37800, 5040, 6399
        ] do
            testCase $"Length is the same as from Wwise ({rate} Hz, {frames} samples)" <| fun _ ->
                Expect.equal (Resampler.OutputLength(frames, rate, TargetRate)) expected "Number of samples is correct"
    ]
