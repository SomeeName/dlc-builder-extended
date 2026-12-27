module VorbisSetupTests

open Expecto
open Rocksmith2014.Audio.Wem.Vorbis
open System
open System.IO

let private setup = VorbisSetup.Stereo48

/// Some entries have no code because the encoder never needs them.
let private hasCode (book: Codebook) entry =
    try
        book.Encode(BitWriter(), entry)
        true
    with :? InvalidOperationException ->
        false

[<Tests>]
let bitTests =
    testList "Bit Reader And Writer Tests" [
        testCase "Lowest bit is written first" <| fun _ ->
            let writer = BitWriter()
            writer.Write(1u, 1)
            writer.Write(0b10u, 2)
            writer.Write(0x1FFu, 9)

            Expect.equal (writer.Finish()) [| 0b11111101uy; 0b00001111uy |] "Bytes are correct"
            Expect.equal (writer.Finish()) Array.empty "Writer starts over"

        testCase "Written values can be read" <| fun _ ->
            let values = [ 5u, 3; 0u, 1; UInt32.MaxValue, 32; 1000u, 10; 1u, 1; 77777u, 17 ]
            let writer = BitWriter()
            for value, bits in values do
                writer.Write(value, bits)

            let reader = BitReader(writer.Finish())
            for value, bits in values do
                Expect.equal (reader.Read bits) value "Value is the same"

        testCase "Reading past the end throws an exception" <| fun _ ->
            Expect.throwsT<EndOfStreamException> (fun () -> BitReader([| 0uy |]).Read 9 |> ignore) "Exception is thrown"
    ]

[<Tests>]
let vorbisSetupTests =
    testList "Vorbis Setup Tests" [
        testCase "Every entry of the codebooks can be written and read" <| fun _ ->
            for number, book in Array.indexed setup.Books do
                for entry in 0 .. book.Entries - 1 do
                    if hasCode book entry then
                        let writer = BitWriter()
                        book.Encode(writer, entry)
                        Expect.equal (book.Decode(BitReader(writer.Finish()))) entry $"Entry {entry} of book {number} is the same"

        testCase "Closest vector of the residue books is found and subtracted" <| fun _ ->
            let numbers =
                setup.Residues
                |> Seq.collect _.StageBooks
                |> Seq.concat
                |> Seq.filter (fun number -> number >= 0)
                |> Seq.distinct

            for number in numbers do
                let book = setup.Books[number]
                let random = Random number
                let entries = [| 0 .. book.Entries - 1 |] |> Array.filter (hasCode book)
                let error (values: int array) entry =
                    values |> Array.mapi (fun i x -> pown (x - book.ValueAt(entry, i)) 2) |> Array.sum

                for _ in 1..50 do
                    let values = Array.init book.Dimensions (fun _ -> random.Next(-2, 3))
                    let rest = Array.copy values

                    let entry = book.EncodeVector(Span rest)

                    Expect.contains entries entry "Entry has a code"
                    Expect.equal (error values entry) (entries |> Array.map (error values) |> Array.min) "No other entry is closer"
                    let sum = Array.mapi (fun i x -> x + book.ValueAt(entry, i)) rest
                    Expect.equal sum values $"Vector and rest give the values (book {number})"

        testCase "Floors cover the blocks" <| fun _ ->
            for block, bins in [ 0, 128; 1, 1024 ] do
                let floor = setup.Floors[block]

                Expect.equal floor.Posts[0] 0 "First post is at the start"
                Expect.equal floor.Posts[1] bins "Second post is at the end"
                Expect.isLessThanOrEqual (Seq.max (Seq.concat floor.SubclassBooks)) (setup.Books.Length - 1) "Books exist"
                Expect.equal floor.Multiplier 2 "Curve has 128 steps"
                Expect.hasLength (Array.distinct floor.Posts) floor.Posts.Length "Posts are different"
                Expect.all floor.Posts (fun post -> post <= bins) "Posts are inside the block"

        testCase "Residues fit into the blocks" <| fun _ ->
            for block, bins in [ 0, 128; 1, 1024 ] do
                let residue = setup.Residues[block]

                Expect.equal residue.Begin 0 "Residue starts at the first bin"
                Expect.isLessThanOrEqual residue.End (2 * bins) "Both channels fit"
                Expect.equal (residue.End % residue.PartitionSize) 0 "Partitions fit"
                Expect.isLessThan residue.ClassBook setup.Books.Length "Class book exists"
    ]
