module WemCreatorTests

open Expecto
open Rocksmith2014.Audio
open Rocksmith2014.Audio.WemCreator
open System
open System.IO

let private withTempDirectory (test: string -> Async<unit>) =
    async {
        let dir = Directory.CreateTempSubdirectory("wem_test").FullName

        try
            do! test dir
        finally
            Directory.Delete(dir, recursive = true)
    }

let private copyTo dir (file: string) =
    let target = Path.Combine(dir, Path.GetFileName(file))
    File.Copy(file, target)
    target

let private wrongPath = Some "does_not_exist"

let private catchError (task: Async<'a>) =
    async {
        match! Async.Catch task with
        | Choice1Of2 _ -> return failtest "No exception was thrown"
        | Choice2Of2 ex -> return ex
    }

/// Changes the number of channels in the header of a wave file.
let private setChannels (count: byte) path =
    let bytes = File.ReadAllBytes(path)
    bytes[22] <- count
    bytes[32] <- count * (bytes[34] / 8uy) // size of one sample of all channels
    File.WriteAllBytes(path, bytes)

[<Tests>]
let tests =
    testList "Wem Creator Tests" [
        for file in [ TestFiles.WaveFile; TestFiles.VorbisFile; TestFiles.FlacFile ] do
            testAsync $"Built-in encoder converts {Path.GetExtension file} files without Wwise" {
                do! withTempDirectory (fun dir ->
                    async {
                        let source = copyTo dir file

                        let! result = convertToWem BuiltInEncoder wrongPath source
                        let wem = File.ReadAllBytes(Path.ChangeExtension(source, "wem"))

                        Expect.equal result [| source |] "Source file is returned"
                        Expect.isGreaterThan wem.Length 100_000 "File is larger than 100KB"
                        Expect.equal (BitConverter.ToUInt32(wem, 40)) 3u "Channel mask is correct"
                        Expect.hasLength (Directory.GetFiles dir) 2 "There are no temporary files"
                    })
            }

        testAsync "Existing wem file is replaced" {
            do! withTempDirectory (fun dir ->
                async {
                    let source = copyTo dir TestFiles.WaveFile
                    let wemPath = Path.ChangeExtension(source, "wem")
                    File.WriteAllText(wemPath, "old")

                    let! _ = convertToWem BuiltInEncoder None source

                    Expect.isGreaterThan (FileInfo(wemPath).Length) 100_000L "File is larger than 100KB"
                })
        }

        testAsync "Failed conversion keeps the old file and tells what to do" {
            do! withTempDirectory (fun dir ->
                async {
                    let source = copyTo dir TestFiles.WaveFile
                    let wemPath = Path.ChangeExtension(source, "wem")
                    File.WriteAllText(wemPath, "old")
                    setChannels 9uy source

                    let! error = convertToWem BuiltInEncoder None source |> catchError

                    Expect.stringContains error.Message (Path.GetFileName source) "File is named"
                    Expect.stringContains error.Message "from 1 to 8 channels" "Reason is given"
                    Expect.stringContains error.Message "install Wwise" "Solution is given"
                    Expect.equal (File.ReadAllText wemPath) "old" "Old file was not changed"
                    Expect.hasLength (Directory.GetFiles dir) 2 "There are no temporary files"
                })
        }

        testAsync "Damaged file gives a message with the file name" {
            do! withTempDirectory (fun dir ->
                async {
                    for extension in [ "wav"; "ogg"; "flac" ] do
                        let source = Path.Combine(dir, $"damaged.{extension}")
                        File.WriteAllText(source, String('x', 1000))

                        let! error = convertToWem BuiltInEncoder None source |> catchError

                        Expect.stringContains error.Message $"damaged.{extension}" "File is named"
                        Expect.isFalse (File.Exists(Path.ChangeExtension(source, "wem"))) "No wem file was created"
                })
        }

        testAsync "Many files can be converted at the same time" {
            do! withTempDirectory (fun dir ->
                async {
                    let sources =
                        Array.init 6 (fun number ->
                            let source = Path.Combine(dir, $"{number}.wav")
                            File.Copy(TestFiles.WaveFile, source)
                            source)

                    let! _ = sources |> Array.map (convertToWem BuiltInEncoder None) |> Async.Parallel

                    let results = sources |> Array.map (fun source -> File.ReadAllBytes(Path.ChangeExtension(source, "wem")))
                    Expect.allEqual results results[0] "All files are the same"
                })
        }

        testAsync "Wwise is used if it is selected" {
            do! withTempDirectory (fun dir ->
                async {
                    let source = copyTo dir TestFiles.WaveFile

                    // The file exists, but it is not the Wwise console
                    let! error = convertToWem WwiseEncoder (Some source) source |> catchError

                    Expect.stringContains error.Message "Wwise console" "Path to Wwise was checked"
                })
        }

        testAsync "Built-in encoder is used if Wwise is selected, but cannot be found" {
            do! withTempDirectory (fun dir ->
                async {
                    let source = copyTo dir TestFiles.WaveFile

                    let! _ = convertToWem WwiseEncoder wrongPath source

                    Expect.isTrue (File.Exists(Path.ChangeExtension(source, "wem"))) "Wem file was created"
                    Expect.isTrue (isWwiseMissing WwiseEncoder wrongPath) "Wwise is missing"
                    Expect.isFalse (isWwiseMissing BuiltInEncoder wrongPath) "Wwise is not needed"
                })
        }
    ]
