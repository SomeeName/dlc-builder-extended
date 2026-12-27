module TransformTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

/// Noise from -0.5 to 0.5.
let private createNoise count =
    let random = Random 1
    Array.init count (fun _ -> random.NextSingle() - 0.5f)

/// The MDCT as in the Vorbis specification, without any shortcuts.
let private slowMdct (input: float32 array) =
    let n = input.Length

    Array.init (n / 2) (fun k ->
        let sum =
            input
            |> Array.mapi (fun i x ->
                float x * Math.Cos(2. * Math.PI / float n * (float i + 0.5 + float n / 4.) * (float k + 0.5)))
            |> Array.sum
        sum * 4. / float n)

/// The Fourier transform without any shortcuts, in the order re(0), re(1), im(1) ... re(n/2).
let private slowFft (input: float32 array) =
    let n = input.Length
    let sum f k = input |> Array.mapi (fun i x -> float x * f (2. * Math.PI * float (i * k % n) / float n)) |> Array.sum

    Array.init n (fun i ->
        let k = (i + 1) / 2
        if i % 2 = 1 || i = 0 then sum Math.Cos k else -(sum Math.Sin k))

let private expectClose limit (expected: float array) (actual: float32 array) =
    Expect.hasLength actual expected.Length "Number of values is correct"
    Array.iteri2 (fun i x (y: float32) -> Expect.isLessThan (abs (x - float y)) limit $"Value {i} is correct") expected actual

[<Tests>]
let transformTests =
    testList "Transform Tests" [
        for size in [ 128; 256; 2048 ] do
            testCase $"MDCT with {size} samples gives the values of the formula" <| fun _ ->
                let input = createNoise size
                let output = Array.zeroCreate (size / 2)

                Mdct(size).Forward(ReadOnlySpan input, Span output)

                expectClose 1e-5 (slowMdct input) output

        for size in [ 128; 256; 512; 2048 ] do
            testCase $"FFT with {size} samples gives the values of the formula" <| fun _ ->
                let data = createNoise size
                let expected = slowFft data

                RealFft(size).Forward(Span data)

                expectClose 1e-3 expected data

        testCase "MDCT can write over its input" <| fun _ ->
            let input = createNoise 128
            let output = Array.zeroCreate 64
            let mdct = Mdct 128

            mdct.Forward(ReadOnlySpan input, Span output)
            mdct.Forward(ReadOnlySpan input, Span input)

            Expect.equal input[..63] output "Result is the same"
    ]
