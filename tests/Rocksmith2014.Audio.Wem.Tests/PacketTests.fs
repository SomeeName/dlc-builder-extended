module PacketTests

open Expecto
open Rocksmith2014.Audio.Wem.Vorbis
open System

let private setup = VorbisSetup.Stereo48
let private Blocks = [ 0, 128; 1, 1024 ]

let private createFloor block bins = FloorEncoder(setup.Floors[block], setup.Books, bins, (block = 1))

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
    let angle = if magnitude > 0 then a - b else b - a
    if angle >= 2 * abs magnitude then -magnitude, -angle else magnitude, angle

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
