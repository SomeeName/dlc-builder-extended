module NoteConversionTests

open Expecto
open Rocksmith2014.EOF.EOFTypes
open Rocksmith2014.EOF.ProGuitarWriter
open Rocksmith2014.EOF.NoteConverter
open Rocksmith2014.XML
open System.IO

let private slidingNote time string fret slideTo =
    Note(Time = time, String = string, Fret = fret, SlideTo = slideTo, Sustain = 100)

let private unpitchedSlidingNote time string fret slideTo =
    Note(Time = time, String = string, Fret = fret, SlideUnpitchTo = slideTo, Sustain = 100)

let private createChord (notes: Note list) =
    let template = ChordTemplate()
    notes |> List.iter (fun n -> template.Frets[int n.String] <- n.Fret)
    template, Chord(Time = notes.Head.Time, ChordId = 0s, ChordNotes = ResizeArray(notes))

let private convertAndPrepare capo (chordNotes: Note list) (notes: Note list) =
    let level = Level(Notes = ResizeArray(notes))
    let inst = InstrumentalArrangement(Levels = ResizeArray.singleton level, MetaData = MetaData(Capo = capo))

    if not chordNotes.IsEmpty then
        let template, chord = createChord chordNotes
        inst.ChordTemplates.Add(template)
        level.Chords.Add(chord)

    let notes, _, techNotes = convertNotes inst
    prepareNotes Array.empty inst notes, prepareTechNotes inst techNotes

/// Reads the byte after the note flags, where EOF stores the end fret of a slide.
let private writtenSlideEnd (note: EOFNote) =
    use stream = new MemoryStream()
    BinaryWriterBuilder.binaryWriter { [| note |] } |> BinaryWriterBuilder.toStream stream
    use reader = new BinaryReader(new MemoryStream(stream.ToArray()))
    reader.ReadInt32() |> ignore // Number of notes
    reader.ReadBytes(int (reader.ReadInt16())) |> ignore // Chord name
    reader.ReadBytes(4 + note.Frets.Length + 1) |> ignore // Chord number, difficulty, bit flags, frets, legacy flags
    reader.ReadBytes(3 * sizeof<uint>) |> ignore // Position, length, flags
    reader.ReadByte()

[<Tests>]
let tests =
    testList "EOF note conversion tests" [
        test "Capo fret is reduced from notes" {
            let inst =
                let notes = [
                    Note(Time = 100, Fret = 0y)
                    Note(Time = 200, Fret = 5y)
                    Note(Time = 300, Fret = 8y)
                    Note(Time = 300, Fret = 7y, String = 2y)
                ]
                let level = Level(Notes = ResizeArray(notes))
                let metadata = MetaData(Capo = 2y)
                InstrumentalArrangement(Levels = ResizeArray.singleton level, MetaData = metadata)

            let notes =
                convertNotes inst
                |> fun (n, _, _) -> prepareNotes Array.empty inst n

            Expect.equal notes[0].Frets[0] 0uy "1st note fret correct"
            Expect.equal notes[1].Frets[0] 3uy "2nd note fret correct"
            Expect.equal notes[2].Frets[0] 6uy "3rd note fret correct"
            Expect.equal notes[2].Frets[1] 5uy "4th note fret correct"
        }

        test "Slide end of a chord is the target of its lowest fret" {
            // The higher string has the lower fret
            let chord = [ slidingNote 100545 4y 10y 11y; slidingNote 100545 5y 8y 9y ]
            let splitNotes = [ slidingNote 100818 4y 11y 10y; slidingNote 100818 5y 9y 8y ]

            let notes, _ = convertAndPrepare 0y chord splitNotes

            Expect.sequenceEqual (notes |> Array.map writtenSlideEnd) [ 9uy; 8uy ] "Slide ends are correct"
        }

        test "Slide end of a chord is correct when the lowest string has the lowest fret" {
            let chord = [ slidingNote 100 4y 8y 9y; slidingNote 100 5y 10y 11y ]
            let splitNotes = [ slidingNote 200 4y 9y 8y; slidingNote 200 5y 11y 10y ]

            let notes, _ = convertAndPrepare 0y chord splitNotes

            Expect.sequenceEqual (notes |> Array.map writtenSlideEnd) [ 9uy; 8uy ] "Slide ends are correct"
        }

        test "Unpitched slide end of a chord is the target of its lowest fret" {
            let chord = [ unpitchedSlidingNote 100 4y 10y 5y; unpitchedSlidingNote 100 5y 8y 3y ]

            let notes, _ = convertAndPrepare 0y chord []

            Expect.equal (writtenSlideEnd notes[0]) 3uy "Slide end is correct"
        }

        test "Capo fret is reduced from the slide end of a chord" {
            let chord = [ slidingNote 100 4y 10y 11y; slidingNote 100 5y 8y 9y ]

            let notes, _ = convertAndPrepare 2y chord []

            Expect.equal (writtenSlideEnd notes[0]) 7uy "Slide end is correct"
        }

        test "Strings that slide different distances get their own slide ends" {
            let chord = [ slidingNote 100 4y 10y 12y; slidingNote 100 5y 8y 9y ]

            let notes, techNotes = convertAndPrepare 0y chord []

            Expect.equal notes[0].SlideEndFret ValueNone "Chord has no slide end"
            Expect.sequenceEqual (techNotes |> Array.map writtenSlideEnd) [ 12uy; 9uy ] "Tech note slide ends are correct"
        }

        test "Slide end is relative to a lower fret in the handshape" {
            // Only the 10th fret is played, the 8th fret of the handshape becomes a ghost note
            let level = Level(Notes = ResizeArray([ slidingNote 100 4y 10y 11y; slidingNote 200 4y 10y 1y ]))
            level.HandShapes.AddRange([ HandShape(0s, 100, 190); HandShape(0s, 200, 290) ])
            let inst = InstrumentalArrangement(Levels = ResizeArray.singleton level)
            let template, _ = createChord [ Note(String = 4y, Fret = 10y); Note(String = 5y, Fret = 8y) ]
            inst.ChordTemplates.Add(template)

            let notes, _, techNotes = convertNotes inst

            Expect.equal (writtenSlideEnd notes[0]) 9uy "Slide end is correct"
            // Sliding down 9 frets from the 8th fret is not possible, so the string needs its own slide end
            Expect.equal notes[1].SlideEndFret ValueNone "Second note has no slide end"
            Expect.equal (writtenSlideEnd (Array.head techNotes[1])) 1uy "Tech note slide end is correct"
        }

        test "Capo fret is not reduced from a muted open string" {
            let notes, _ = convertAndPrepare 2y [] [ Note(Time = 100, Fret = 0y, IsFretHandMute = true) ]

            Expect.equal notes[0].Frets[0] 128uy "Muted open string is unchanged"
        }

        test "Note on a string that is not in the handshape is kept" {
            let notes = [ 0y, 12y; 1y, 12y; 2y, 14y ] |> List.map (fun (string, fret) -> Note(Time = 100, String = string, Fret = fret))
            let level = Level(Notes = ResizeArray(notes))
            level.HandShapes.Add(HandShape(0s, 100, 200))
            let inst = InstrumentalArrangement(Levels = ResizeArray.singleton level)
            let template, _ = createChord notes[0..1]
            inst.ChordTemplates.Add(template)

            let notes, fingering, _ = convertNotes inst

            Expect.equal notes[0].BitFlag 0b111uy "All strings are used"
            Expect.equal notes[0].GhostBitFlag 0uy "No string is a ghost note"
            Expect.sequenceEqual notes[0].Frets [ 12uy; 12uy; 14uy ] "Frets are correct"
            Expect.hasLength fingering[0] 3 "Each string has a finger"
        }

        test "Capo fret is reduced from the slide ends of tech notes" {
            let chord = [ slidingNote 100 4y 10y 12y; slidingNote 100 5y 8y 9y ]

            let _, techNotes = convertAndPrepare 2y chord []

            Expect.sequenceEqual (techNotes |> Array.map writtenSlideEnd) [ 10uy; 7uy ] "Slide ends are correct"
        }

        test "Sustains in a handshape are not changed" {
            let singleNote = Note(Time = 100, String = 4y, Fret = 10y)
            let level = Level(Notes = ResizeArray.singleton singleNote)
            level.HandShapes.AddRange([ HandShape(0s, 100, 900); HandShape(0s, 1000, 1900) ])
            let inst = InstrumentalArrangement(Levels = ResizeArray.singleton level)
            let template, chord = createChord [ Note(Time = 1000, String = 4y, Fret = 10y, Sustain = 300); Note(Time = 1000, String = 5y, Fret = 8y, Sustain = 300) ]
            inst.ChordTemplates.Add(template)
            level.Chords.Add(chord)

            let notes, _, _ = convertNotes inst
            let handShapes = HandShapes.convertHandShapes inst notes
            let notes = prepareNotes handShapes inst notes

            Expect.sequenceEqual (notes |> Array.map (fun n -> n.Length)) [ 1u; 300u ] "Lengths are unchanged"
            Expect.all handShapes (fun h -> h.IsSectionCreated) "Handshapes are written as sections"
        }

        test "Muted note keeps its sustain" {
            let notes, _ = convertAndPrepare 0y [] [ Note(Time = 100, Fret = 5y, Sustain = 500, IsPalmMute = true) ]

            Expect.equal notes[0].ExtendedNoteFlags EOFExtendedNoteFlag.SUSTAIN "Sustain flag is set"
        }

        test "Fingering comes from the chord for strings that are not in the handshape" {
            let template, chord = createChord [ Note(Time = 100, String = 1y, Fret = 6y); Note(Time = 100, String = 2y, Fret = 6y) ]
            let handshapeTemplate, _ = createChord [ Note(String = 2y, Fret = 6y); Note(String = 3y, Fret = 6y) ]
            template.Fingers[1] <- 3y
            handshapeTemplate.Fingers[2] <- 2y
            handshapeTemplate.Fingers[3] <- 2y
            let level = Level(Chords = ResizeArray.singleton chord)
            level.HandShapes.Add(HandShape(1s, 100, 200))
            let inst = InstrumentalArrangement(Levels = ResizeArray.singleton level)
            inst.ChordTemplates.AddRange([ template; handshapeTemplate ])

            let _, fingering, _ = convertNotes inst

            Expect.sequenceEqual fingering[0] [ 3uy; 2uy; 2uy ] "Fingering is correct"
        }

        test "Last bend value of a linked note stays on that note" {
            // EOF assigns a tech note at the start of the next note to the next note
            let bendValues = ResizeArray([ BendValue(150, 1f); BendValue(200, 2f) ])
            let linked = Note(Time = 100, Fret = 5y, Sustain = 100, IsLinkNext = true, MaxBend = 2f, BendValues = bendValues)

            let _, techNotes = convertAndPrepare 0y [] [ linked; Note(Time = 200, Fret = 5y) ]

            Expect.sequenceEqual (techNotes |> Array.map (fun n -> n.Position)) [ 150u; 199u ] "Bend positions are correct"
        }

        test "Text is written as UTF-8" {
            use stream = new MemoryStream()
            BinaryWriterBuilder.binaryWriter { "né" } |> BinaryWriterBuilder.toStream stream

            Expect.sequenceEqual (stream.ToArray()) [ 3uy; 0uy; byte 'n'; 0xC3uy; 0xA9uy ] "Length and text are correct"
        }

        test "Sustain is kept when only the other string of a chord is linked" {
            let template, chord = createChord [ Note(Time = 100, String = 3y, Fret = 5y, Sustain = 200); Note(Time = 100, String = 4y, Fret = 5y, Sustain = 200, IsLinkNext = true) ]
            chord.IsLinkNext <- true
            let inst = InstrumentalArrangement(Levels = ResizeArray.singleton (Level(Chords = ResizeArray.singleton chord)))
            inst.ChordTemplates.Add(template)

            let _, _, techNotes = convertNotes inst

            let isSustained = techNotes[0] |> Array.exists (fun n -> n.BitFlag = 8uy && n.ExtendedNoteFlags = EOFExtendedNoteFlag.SUSTAIN)
            Expect.isTrue isSustained "String that is not linked has the sustain flag"
        }

        test "Only the lowest levels lose handshape sections when there are too many for EOF" {
            let template, _ = createChord [ Note(String = 3y, Fret = 5y); Note(String = 4y, Fret = 5y) ]
            let createLevel count =
                let level = Level()
                for i in 1..count do
                    let time = i * 1000
                    let _, chord = createChord [ Note(Time = time, String = 3y, Fret = 5y, Sustain = 200); Note(Time = time, String = 4y, Fret = 5y, Sustain = 200) ]
                    level.Chords.Add(chord)
                    level.HandShapes.Add(HandShape(0s, time, time + 900))
                level

            let inst = InstrumentalArrangement(Levels = ResizeArray [ createLevel 3; createLevel 1999 ])
            inst.ChordTemplates.Add(template)

            let notes, _, _ = convertNotes inst
            let handShapes = HandShapes.convertHandShapes inst notes

            let sections = handShapes |> Array.map _.IsSectionCreated
            Expect.sequenceEqual (Array.take 4 sections) [ false; false; true; true ] "First two have no section"
            Expect.hasLength (Array.filter id sections) 2000 "Number of sections is at the limit"
        }
    ]
