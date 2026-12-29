module HandShapes

open Rocksmith2014.EOF.EOFTypes
open Rocksmith2014.XML
open System.Numerics

/// EOF ignores the handshapes of a track after this many.
[<Literal>]
let private MaxSections = 2000

let private handShapeNotNeeded isArpeggio (notesInHs: EOFNote array) =
    let b = notesInHs |> Array.tryHead |> Option.map (fun x -> x.BitFlag)
    match b with
    | None ->
        // Should never get here
        // There should be always at least a full ghost chord at the start of the handshape
        false
    | Some b ->
        // Exclude if not an arpeggio and all the chords are the same in the handshape
        not isArpeggio
        && notesInHs |> Array.forall (fun n -> n.BitFlag = b && n.Flags &&& EOFNoteFlag.SPLIT = EOFNoteFlag.ZERO)

let private isSingleNote (note: EOFNote) =
    BitOperations.PopCount(uint (note.BitFlag &&& ~~~note.GhostBitFlag)) = 1

/// A chord without a sustain can be made as long as the handshape, since EOF does not export that length as a sustain.
let private canAdjustSustain (note: EOFNote) (newSustain: uint) =
    note.Length = newSustain || (note.Length <= 1u && not (isSingleNote note))

/// Handshapes that can also be written as chord lengths, but only by changing sustains.
type private HandShapeConversion =
    | Final of HsResult
    | SectionOrSustains of section: EOFSection * updates: SustainAdjustment array

/// Uses sections, except for the lowest levels when there would be too many of them.
let private limitSections results =
    let isSection = function Final(AdjustSustains _) -> false | _ -> true
    let excess = (results |> Array.filter isSection).Length - MaxSections

    (excess, results)
    ||> Array.mapFold (fun excess result ->
        match result with
        | Final result -> result, excess
        | SectionOrSustains(_, updates) when excess > 0 -> AdjustSustains updates, excess - 1
        | SectionOrSustains(section, _) -> SectionCreated section, excess)
    |> fst

let convertHandShapes (inst: InstrumentalArrangement) (notes: EOFNote array) =
    inst.Levels
    |> Seq.mapi (fun diff level ->
        let diff = byte diff

        level.HandShapes.ToArray()
        |> Array.map (fun hs ->
            let notesInHs =
                notes
                |> Array.filter (fun n ->
                    n.Difficulty = diff && (int n.Position >= hs.StartTime && int n.Position < hs.EndTime))

            let isArpeggio = inst.ChordTemplates[int hs.ChordId].IsArpeggio

            let updates =
                notesInHs
                |> Array.mapi (fun i n ->
                    match notesInHs |> Array.tryItem (i + 1) with
                    | Some next ->
                        { Difficulty = diff; Time = n.Position; NewSustain = next.Position - n.Position - 5u }
                    | None ->
                        { Difficulty = diff; Time = n.Position; NewSustain = uint hs.EndTime - n.Position })

            // EOF counts the end time as a part of the section, so sections must not touch
            let isTouching = level.HandShapes.Exists(fun other -> other.StartTime = hs.EndTime)
            let endTime = if isTouching then hs.EndTime - 1 else hs.EndTime
            let section =
                EOFSection.Create(diff, uint hs.StartTime, uint endTime, if isArpeggio then 0u else 2u)

            if not (handShapeNotNeeded isArpeggio notesInHs) then
                Final(SectionCreated section)
            elif Array.forall2 (fun n update -> canAdjustSustain n update.NewSustain) notesInHs updates then
                Final(AdjustSustains updates)
            else
                SectionOrSustains(section, updates)
        )
    )
    |> Array.concat
    |> limitSections
