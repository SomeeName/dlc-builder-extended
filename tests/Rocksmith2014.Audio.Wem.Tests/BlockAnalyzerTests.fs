module BlockAnalyzerTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

let private SampleRate = 48000

/// A tone in the middle of a bin of the long block.
let private createTone bin gain frames =
    let step = MathF.PI * (float32 bin + 0.5f) / 1024f
    Array.init frames (fun i -> gain * MathF.Sin(float32 i * step))

/// Analyzes all blocks and calls the function after each one.
let private analyze (left: float32 array) (right: float32 array) check =
    let struct (pcm, blocks) = BlockPlanner.Plan [| left; right |]
    let analyzer = BlockAnalyzer(2, SampleRate)

    for block in blocks do
        analyzer.Analyze(&block, pcm)
        check block analyzer.Channels

let private isInside (block: Block) frames =
    block.Start >= BlockPlanner.Lead && block.Start + block.Size <= BlockPlanner.Lead + frames

[<Tests>]
let blockAnalyzerTests =
    testList "Block Analyzer Tests" [
        testCase "Tone is above the mask at its frequency only" <| fun _ ->
            let frames, bin = 20000, 100
            let mutable count = 0

            analyze (createTone bin 0.5f frames) (Array.zeroCreate frames) (fun block channels ->
                if block.Kind = BlockKind.Long && isInside block frames then
                    count <- count + 1
                    let left, right = channels[0], channels[1]
                    // Everything below -80 dB is only rounding
                    let audible = [ for i in 0..1023 do if left.Levels[i] > max left.Mask[i] (-80f) then i ]

                    Expect.exists audible (fun i -> abs (i - bin) <= 1) "Tone can be heard"
                    Expect.all audible (fun i -> abs (i - bin) <= 3) "Nothing else can be heard"
                    Expect.all right.Coefficients (fun x -> x = 0f) "Other channel is silent")

            Expect.isGreaterThan count 5 "There are long blocks"

        testCase "Level is the size of the coefficient in dB" <| fun _ ->
            analyze (createTone 100 0.5f 20000) (createTone 50 0.1f 20000) (fun block channels ->
                if block.Kind = BlockKind.Long then
                    // The coefficients near the tone are not lowered much
                    let left = channels[0]
                    let level = 20f * MathF.Log10(abs left.Coefficients[100] + 1e-9f)
                    if level > -30f then
                        Expect.isLessThan (abs (left.Levels[100] - level)) 1.5f "Level is correct")

        testCase "Rise is the difference to the last block" <| fun _ ->
            let tone = createTone 100 0.1f 40000
            let mutable last = None
            let mutable count = 0

            analyze tone tone (fun block channels ->
                let channel = channels[0]
                if not block.IsLong then
                    Expect.all channel.Rise[..127] (fun x -> x = 0f) "Short blocks have no rises"

                match last with
                | Some (levels: float32 array) when block.IsLong ->
                    for i in 0..1023 do
                        if channel.Rise[i] <> 0f then
                            count <- count + 1
                            Expect.equal channel.Rise[i] (channel.Levels[i] - levels[i]) "Rise is correct"
                | _ -> ()

                last <- if block.IsLong && block.NextIsLong then Some(Array.copy channel.Levels) else None)

            Expect.isGreaterThan count 0 "There are rises"

        testCase "Click in a quiet sound gives finite values" <| fun _ ->
            let sound = createTone 20 0.01f 20000
            for i in 10000..10020 do
                sound[i] <- 0.9f

            let kinds = Collections.Generic.HashSet<BlockKind>()
            analyze sound sound (fun block channels ->
                kinds.Add block.Kind |> ignore
                for channel in channels do
                    let bins = block.Size / 2 - 1
                    Expect.all channel.Mask[..bins] Single.IsFinite "Mask is finite"
                    Expect.all channel.Coefficients[..bins] Single.IsFinite "Coefficients are finite")

            Expect.equal kinds.Count 4 "All kinds of blocks are used"
    ]
