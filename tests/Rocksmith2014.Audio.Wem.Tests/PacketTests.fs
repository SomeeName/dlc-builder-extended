module PacketTests

open Expecto
open Rocksmith2014.Audio.Wem.Vorbis
open System

let private setup = VorbisSetup.Stereo48
let private Blocks = [ 0, 128; 1, 1024 ]

let private createFloor block bins = FloorEncoder(setup.Floors[block], setup.Books, bins, (block = 1))

/// Reads the posts of a floor curve as a decoder does.
let private decodePosts (floor: FloorSetup) (reader: BitReader) =
    let range = 128
    Expect.equal (reader.Read 1) 1u "Block has a curve"

    let values =
        [| int (reader.Read 7)
           int (reader.Read 7)
           for partition in floor.PartitionClasses do
               let bits = floor.ClassSubclassBits[partition]
               let mutable word = if bits > 0 then setup.Books[floor.ClassMasterBooks[partition]].Decode reader else 0
               for _ in 1 .. floor.ClassDimensions[partition] do
                   let book = floor.SubclassBooks[partition][word &&& ((1 <<< bits) - 1)]
                   word <- word >>> bits
                   if book >= 0 then setup.Books[book].Decode reader else 0 |]

    let posts = Array.copy values
    for i in 2 .. posts.Length - 1 do
        let earlier = [ 0 .. i - 1 ]
        let low = earlier |> List.filter (fun j -> floor.Posts[j] < floor.Posts[i]) |> List.maxBy (fun j -> floor.Posts[j])
        let high = earlier |> List.filter (fun j -> floor.Posts[j] > floor.Posts[i]) |> List.minBy (fun j -> floor.Posts[j])
        let difference = posts[high] - posts[low]
        let offset = abs difference * (floor.Posts[i] - floor.Posts[low]) / (floor.Posts[high] - floor.Posts[low])
        let predicted = posts[low] + sign difference * offset

        let below, above = predicted, range - predicted
        let value = values[i]
        posts[i] <-
            if value >= 2 * min below above then
                if above > below then value else range - 1 - value
            elif value % 2 = 1 then
                predicted - (value + 1) / 2
            else
                predicted + value / 2

    posts

[<Tests>]
let floorTests =
    testList "Floor Encoder Tests" [
        for block, bins in Blocks do
            testCase $"Curve follows the mask ({bins} bins)" <| fun _ ->
                // A slope from -40 to -80 dB; every bin is louder than the mask
                let mask = Array.init bins (fun i -> -40f - 40f * float32 i / float32 bins)
                let levels = mask |> Array.map (fun x -> x + 10f)
                let floor = createFloor block bins
                let curve = Array.zeroCreate bins

                let posts = floor.Fit(ReadOnlySpan mask, ReadOnlySpan levels)
                floor.Write(BitWriter(), posts, Span curve)

                Array.iter2
                    (fun (x: float32) y -> Expect.isLessThan (abs (20f * MathF.Log10 x - y)) 2f "Curve is close to the mask")
                    curve
                    mask

            testCase $"Points of the curve can be decoded again ({bins} bins)" <| fun _ ->
                let floor = createFloor block bins
                let random = Random 1

                for _ in 1..200 do
                    // Steps with random heights, so that many points are far away from the line
                    let steps = Array.init 32 (fun _ -> -10f - 120f * random.NextSingle())
                    let mask = Array.init bins (fun i -> steps[i * 32 / bins])
                    let writer = BitWriter()

                    let posts = floor.Fit(ReadOnlySpan mask, ReadOnlySpan(Array.create bins 0f))
                    floor.Write(writer, posts, Span(Array.zeroCreate bins))
                    let decoded = decodePosts setup.Floors[block] (BitReader(writer.Finish()))

                    // Points on the line between their neighbours are marked with a high bit and not stored
                    for post, value in Array.zip posts decoded do
                        if post < 0x8000 then
                            Expect.equal value (post / 8) "Point is the same"

            testCase $"Block that cannot be heard is one bit ({bins} bins)" <| fun _ ->
                let floor = createFloor block bins
                let curve = Array.create bins 1f
                let writer = BitWriter()

                let posts = floor.Fit(ReadOnlySpan(Array.create bins -50f), ReadOnlySpan(Array.create bins -200f))
                floor.Write(writer, posts, Span curve)

                Expect.isNull posts "There are no posts"
                Expect.equal (writer.Finish()) [| 0uy |] "Only an empty bit is written"
                Expect.all curve (fun x -> x = 0f) "Curve is empty"
    ]

/// Couples a block with a floor of one, so the values only get rounded.
let private couple (left: float32 array) (right: float32 array) =
    let bins = left.Length
    let empty () = Array.init 2 (fun _ -> Array.zeroCreate<float32> bins)
    let floors = Array.init 2 (fun _ -> Array.create bins 1f)
    let output = Array.init 2 (fun _ -> Array.zeroCreate<int> bins)
    StereoCoupler().Couple(bins, [| left; right |], empty (), floors, ReadOnlySpan [| true; true |], output)
    output[0], output[1]

/// The decoder's way back from magnitude and angle to left and right.
let private decouple magnitude angle =
    match magnitude > 0, angle > 0 with
    | true, true -> magnitude, magnitude - angle
    | true, false -> magnitude + angle, magnitude
    | false, true -> magnitude, magnitude + angle
    | false, false -> magnitude - angle, magnitude

[<Tests>]
let couplerTests =
    testList "Stereo Coupler Tests" [
        testCase "Low bins keep both channels" <| fun _ ->
            let random = Random 1
            let create () = Array.init 1024 (fun _ -> float32 (random.Next(-20, 21)))
            let left, right = create (), create ()

            let magnitudes, angles = couple left right

            for i in 0 .. 1024 / 3 - 33 do
                Expect.equal (decouple magnitudes[i] angles[i]) (int left[i], int right[i]) $"Bin {i} is the same"

        testCase "Quiet high bins with opposite phases keep both channels" <| fun _ ->
            let quiet = Array.create 1024 1f
            let magnitudes, angles = couple quiet (quiet |> Array.map (~-))

            for i in 400..500 do
                Expect.equal (decouple magnitudes[i] angles[i]) (1, -1) $"Bin {i} is the same"

        testCase "Quiet high bins only keep the magnitude" <| fun _ ->
            let quiet = Array.create 1024 1f
            let magnitudes, angles = couple quiet quiet

            Expect.all angles[400..767] (fun x -> x = 0) "Channels are the same"
            Expect.all magnitudes[400..767] (fun x -> x = 1) "Magnitude is kept"
            Expect.all magnitudes[768..] (fun x -> x = 0) "Highest bins are left out"
    ]

/// Magnitude and angle of two values. The books have no code for some pairs that this never gives.
let private join a b =
    let magnitude = if abs a > abs b then a else b
    magnitude, (if magnitude > 0 then a - b else b - a)

/// Reads the values of a residue as a decoder does.
let private decodeResidue (residue: ResidueSetup) (reader: BitReader) =
    let values = Array.zeroCreate<int> (residue.End - residue.Begin)
    let partitions = values.Length / residue.PartitionSize
    let classes = Array.zeroCreate<int> partitions
    let classBook = setup.Books[residue.ClassBook]
    let classCount = residue.StageBooks.Length

    for stage in 0..7 do
        for first in 0 .. classBook.Dimensions .. partitions - 1 do
            if stage = 0 then
                let mutable word = classBook.Decode reader
                for p in first + classBook.Dimensions - 1 .. -1 .. first do
                    if p < partitions then
                        classes[p] <- word % classCount
                    word <- word / classCount

            for p in first .. min (first + classBook.Dimensions) partitions - 1 do
                let number = residue.StageBooks[classes[p]][stage]
                if number >= 0 then
                    let book = setup.Books[number]
                    for at in 0 .. book.Dimensions .. residue.PartitionSize - 1 do
                        let entry = book.Decode reader
                        for i in 0 .. book.Dimensions - 1 do
                            let index = p * residue.PartitionSize + at + i
                            values[index] <- values[index] + book.ValueAt(entry, i)

    values

[<Tests>]
let residueTests =
    testList "Residue Encoder Tests" [
        for block, bins in Blocks do
            testCase $"Values can be decoded again ({bins} bins)" <| fun _ ->
                let residue = setup.Residues[block]
                let random = Random 1
                // Loud at the start, silent at the end, so that all kinds of partitions are used
                let create () =
                    Array.init bins (fun i ->
                        let limit = 40 * (bins - i) / bins * (bins - i) / bins
                        random.Next(-limit, limit + 1))
                let magnitudes, angles = Array.map2 join (create ()) (create ()) |> Array.unzip
                let writer = BitWriter()

                ResidueEncoder(residue, setup.Books).Write(writer, magnitudes, angles)

                let expected =
                    Array.init (residue.End - residue.Begin) (fun i ->
                        let source = if i % 2 = 0 then magnitudes else angles
                        source[(residue.Begin + i) / 2])
                Expect.equal (decodeResidue residue (BitReader(writer.Finish()))) expected "Values are the same"
    ]
