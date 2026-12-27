module Rocksmith2014.Audio.Utils

open System
open System.IO

/// Returns the total length of the audio file at the given path.
let getLength (path: string) =
    using (AudioReader.Create path) (fun audio -> audio.Stream.TotalTime)

/// Writes a file under a temporary name first, so that a failure never leaves an incomplete file at the target path.
let internal replaceFile (targetPath: string) (write: string -> unit) =
    let tempPath = $"%s{targetPath}.%O{Guid.NewGuid()}.tmp"

    try
        write tempPath
        File.Move(tempPath, targetPath, overwrite = true)
    finally
        File.Delete(tempPath)

/// Creates a path for the preview audio file from the given path.
///
/// Example: "some/path/file.ext" -> "some/path/file_preview.wav"
let createPreviewAudioPath (sourcePath: string) =
    let directory = Path.GetDirectoryName(sourcePath)

    let fileName =
        $"%s{Path.GetFileNameWithoutExtension(sourcePath)}_preview.wav"

    Path.Combine(directory, fileName)
