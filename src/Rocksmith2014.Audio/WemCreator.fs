module Rocksmith2014.Audio.WemCreator

open System
open System.IO
open Rocksmith2014.Audio.Wem

/// The program that creates the wem files.
type WemEncoderType =
    | WwiseEncoder
    | BuiltInEncoder

/// Tells whether the built-in encoder has to replace Wwise, because Wwise cannot be found.
let isWwiseMissing (encoder: WemEncoderType) (wwiseConsolePath: string option) =
    encoder = WwiseEncoder && not (Wwise.isInstalled wwiseConsolePath)

/// Reads the source as a wave file. Vorbis and FLAC files are converted first, in the same way as for Wwise.
let private readAsWave (sourcePath: string) =
    let convert (toWav: string -> string -> unit) =
        let tempPath = Path.Combine(Path.GetTempPath(), $"%O{Guid.NewGuid()}.wav")

        try
            toWav sourcePath tempPath
            File.ReadAllBytes(tempPath)
        finally
            File.Delete(tempPath)

    match sourcePath with
    | HasExtension ".wav" -> File.ReadAllBytes(sourcePath)
    | HasExtension ".ogg" -> convert Conversion.oggToWav
    | HasExtension ".flac" -> convert Conversion.flacToWav
    | _ -> raise <| InvalidDataException "Only wave, vorbis and FLAC files are supported."

let private encode (sourcePath: string) =
    try
        let wave = readAsWave sourcePath
        WemEncoder.EncodeWav(ReadOnlySpan wave)
    with
    // Missing or locked files are not a matter of the format
    | ex when not (ex :? IOException || ex :? UnauthorizedAccessException) ->
        let message =
            $"The built-in encoder can't convert the file \"%s{Path.GetFileName(sourcePath)}\".\n"
            + $"%s{ex.Message}\n\n"
            + "Save the audio as a 16-bit or 24-bit stereo wave file with 44.1 or 48 kHz and use that file, "
            + "or install Wwise and select it in the configuration."

        raise <| InvalidDataException(message, ex)

/// Converts the source audio file into a wem file next to it.
/// The built-in encoder is also used if Wwise is selected, but cannot be found.
let convertToWem (encoder: WemEncoderType) (wwiseConsolePath: string option) (sourcePath: string) =
    async {
        // The conversion takes a few seconds, so never do it in the thread of the caller
        do! Async.SwitchToThreadPool()

        match encoder with
        | WwiseEncoder when not (isWwiseMissing encoder wwiseConsolePath) ->
            return! Wwise.convertToWem wwiseConsolePath sourcePath
        | _ ->
            let wem = encode sourcePath
            Utils.replaceFile (Path.ChangeExtension(sourcePath, "wem")) (fun path -> File.WriteAllBytes(path, wem))
            return [| sourcePath |]
    }
