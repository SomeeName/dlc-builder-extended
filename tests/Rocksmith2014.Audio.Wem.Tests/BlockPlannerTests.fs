module BlockPlannerTests

open Expecto
open Rocksmith2014.Audio.Wem.Analysis
open System

/// A quiet tone with one loud click.
let private createClick frames position =
    Array.init frames (fun i ->
        let tone = 0.01f * MathF.Sin(float32 i * 0.05f)
        if i >= position && i < position + 20 then 0.9f else tone)

let private plan (channel: float32 array) =
    let struct (pcm, blocks) = BlockPlanner.Plan [| channel; channel |]
    pcm, List.ofSeq blocks

let private center (block: Block) = block.Start + block.Size / 2

[<Tests>]
let blockPlannerTests =
    testList "Block Planner Tests" [
        testCase "Even sound only has long blocks after the start" <| fun _ ->
            let _, blocks = plan (Array.init 48000 (fun i -> 0.3f * MathF.Sin(float32 i * 0.05f)))

            Expect.isFalse blocks.Head.IsLong "First block is short"
            Expect.isTrue (blocks[3..20] |> List.forall _.IsLong) "The others are long"

        testCase "Blocks around a click are short" <| fun _ ->
            let position = 20000
            let _, blocks = plan (createClick 48000 position)

            let atClick =
                blocks |> List.filter (fun block -> abs (center block - BlockPlanner.Lead - position) < Block.ShortSize / 2)
            Expect.isNonEmpty atClick "There are blocks at the click"
            Expect.isTrue (atClick |> List.forall (fun block -> block.Kind = BlockKind.Impulse)) "They have a transient"
            Expect.exists blocks (fun block -> block.Kind = BlockKind.Padding) "Short blocks lead to it"
            Expect.exists blocks (fun block -> block.Kind = BlockKind.Transition) "Long blocks next to short ones are marked"
            Expect.exists blocks (fun block -> block.Kind = BlockKind.Long) "The rest is long"

        testCase "Blocks are short where a sound stops suddenly" <| fun _ ->
            let position = 20000
            // Noise has no click at its end, unlike a tone
            let random = Random 1
            let sound = Array.init 48000 (fun i -> if i < position then random.NextSingle() - 0.5f else 0f)
            let _, blocks = plan sound

            Expect.exists
                blocks
                (fun block -> not block.IsLong && abs (center block - BlockPlanner.Lead - position) < Block.ShortSize)
                "There are short blocks at the end of the sound"

        for frames in [ 1; 32; 33; 1000; 20000; 48000 ] do
            testCase $"Blocks cover the whole sound without gaps ({frames} samples)" <| fun _ ->
                let pcm, blocks = plan (createClick frames (frames / 2))

                for block, next in List.pairwise blocks do
                    Expect.equal (center next) (center block + (block.Size + next.Size) / 4) "Next block follows directly"
                    Expect.equal next.PreviousIsLong block.IsLong "Block knows the one before"
                    Expect.equal block.NextIsLong next.IsLong "Block knows the one after"

                for block in blocks do
                    if block.IsLong then
                        let expected = if block.PreviousIsLong && block.NextIsLong then BlockKind.Long else BlockKind.Transition
                        Expect.equal block.Kind expected "Long blocks next to a short one are marked"

                Expect.equal (center blocks.Head) BlockPlanner.Lead "First block is at the start"
                Expect.isGreaterThanOrEqual (center (List.last blocks)) (BlockPlanner.Lead + frames) "Last block is at the end"
                Expect.isTrue (blocks |> List.forall (fun block -> block.Start >= 0 && block.Start + block.Size <= pcm[0].Length)) "Samples exist"

        testCase "Sound is continued before the start and after the end" <| fun _ ->
            let sound = Array.init 10000 (fun i -> 0.3f * MathF.Sin(float32 i * 0.05f + 1f))
            let pcm, _ = plan sound

            Expect.equal (pcm[0][BlockPlanner.Lead .. BlockPlanner.Lead + 9999]) sound "Sound itself is not changed"
            let isClose i = abs (pcm[0][BlockPlanner.Lead + i] - 0.3f * MathF.Sin(float32 i * 0.05f + 1f)) < 0.1f
            Expect.all [ -10 .. -1 ] isClose "Samples before the start fit"
            Expect.all [ 10000 .. 10009 ] isClose "Samples after the end fit"
    ]

[<Tests>]
let blockWindowTests =
    testList "Block Window Tests" [
        for previous, current, next in [ true, true, true; false, false, false; false, true, true; true, true, false; false, true, false ] do
            testCase $"Neighbouring blocks add up (long: {previous}, {current}, {next})" <| fun _ ->
                let window isLong previousIsLong nextIsLong =
                    let block = Block(0, isLong, previousIsLong, nextIsLong, BlockKind.Long)
                    let samples = Array.create block.Size 1f
                    BlockWindow.Apply(&block, Span samples)
                    samples

                let first = window current previous next
                let second = window next current true
                let distance = (first.Length + second.Length) / 4

                // From the center of the first block to the center of the second one. Encoder and decoder both apply the window.
                for i in 0 .. distance - 1 do
                    let valueAt (samples: float32 array) at = if at >= 0 && at < samples.Length then samples[at] else 0f
                    let a = valueAt first (first.Length / 2 + i)
                    let b = valueAt second (second.Length / 2 + i - distance)
                    Expect.floatClose Accuracy.medium (float (a * a + b * b)) 1. $"Sum is one at {i}"
    ]

[<Tests>]
let decibelTests =
    testCase "Decibel value is close to the exact one" <| fun _ ->
        for value in [ 1e-6f; 0.001f; 0.3f; 1f; 50f ] do
            Expect.isLessThan (abs (Decibel.From value - 20f * MathF.Log10 value)) 0.6f $"Value for {value} is correct"
