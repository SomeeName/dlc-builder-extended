module MaskTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

let private Kinds = Enum.GetValues<BlockKind>()

let private noiseMask kind (levels: float32 array) =
    let create () = Array.zeroCreate<float32> levels.Length
    let mask, noise, height = create (), create (), create ()
    NoiseMask().Calculate(PsyLook.For kind, kind, ReadOnlySpan levels, Span mask, Span noise, Span height)
    mask, noise, height

let private toneMask kind (levels: float32 array) =
    let mask = Array.zeroCreate<float32> levels.Length
    ToneMask.Calculate(PsyLook.For kind, ReadOnlySpan levels, Span mask, -20f, -20f)
    mask

/// Silence with one loud bin.
let private createTone bins bin = Array.init bins (fun i -> if i = bin then -20f else -140f)

[<Tests>]
let maskTests =
    testList "Mask Tests" [
        for kind in Kinds do
            let look = PsyLook.For kind

            testCase $"Tables fit the block ({kind})" <| fun _ ->
                Expect.equal look.Bins (if kind >= BlockKind.Transition then 1024 else 128) "Number of bins is correct"
                for table in [ look.Ath; look.NoiseOffset; look.PeakCap ] do
                    Expect.hasLength table look.Bins "There is a value for every bin"
                Expect.hasLength look.Octave look.Bins "Every bin has a place on the frequency scale"
                Expect.isTrue (Array.pairwise look.Octave |> Array.forall (fun (a, b) -> a <= b)) "The scale rises"
                Expect.isTrue (Array.pairwise look.Bark |> Array.forall (fun (a, b) -> (a &&& 0xFFFF) <= (b &&& 0xFFFF))) "Ranges move up"

            testCase $"Noise level of even noise is its own level ({kind})" <| fun _ ->
                let _, noise, _ = noiseMask kind (Array.create look.Bins -50f)

                Expect.all noise (fun x -> abs (x + 50f) < 0.1f) "Noise level is correct"

            testCase $"Loud bin sticks out of the noise ({kind})" <| fun _ ->
                let bin = look.Bins / 4
                let levels = Array.init look.Bins (fun i -> if i = bin then -20f else -80f)
                let _, noise, _ = noiseMask kind levels

                Expect.isLessThan noise[bin] (-40f) "Noise level stays below the loud bin"

            testCase $"Tone hides quiet sounds near it, but not itself ({kind})" <| fun _ ->
                let bin = look.Bins / 8
                let mask = toneMask kind (createTone look.Bins bin)
                let silent = toneMask kind (Array.create look.Bins -140f)

                Expect.isLessThan mask[bin] (-20f) "Tone can be heard"
                Expect.isGreaterThan mask[bin] (silent[bin] + 10f) "Mask is higher than without the tone"
                Expect.isGreaterThan mask[bin + 1] (silent[bin + 1] + 10f) "It also covers the next bin"
                Expect.equal mask[0] silent[0] "Far below nothing changes"

            testCase $"Louder tone hides more ({kind})" <| fun _ ->
                let bin = look.Bins / 8
                let loud = createTone look.Bins bin
                let quiet = loud |> Array.map (fun x -> x - 20f)

                Expect.isGreaterThan (Array.item bin (toneMask kind loud)) (Array.item bin (toneMask kind quiet)) "Mask is higher"

        testCase "Noise mask is lowered if a loud start is followed by silence" <| fun _ ->
            let look = PsyLook.For BlockKind.Transition
            let create first second = Array.init Block.LongSize (fun i -> if i < Block.LongSize / 2 then first else second)
            let lower (samples: float32 array) =
                let mask = Array.create 1024 -50f
                NoiseMask.LowerAfterImpulse(look, ReadOnlySpan samples, Span mask)
                mask

            Expect.exists (lower (create 0.5f 0f)) (fun x -> x < -50f) "Mask is lower"
            Expect.all (lower (create 0.5f 0.5f)) (fun x -> x = -50f) "Mask stays if the sound goes on"
            Expect.all (lower (create 0f 0f)) (fun x -> x = -50f) "Mask stays in silence"
    ]
