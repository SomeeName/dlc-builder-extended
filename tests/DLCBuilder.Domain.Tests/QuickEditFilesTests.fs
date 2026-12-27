module QuickEditFilesTests

open DLCBuilder
open Expecto
open Rocksmith2014.Common
open Rocksmith2014.DLCProject
open System
open System.IO
open System.Threading.Tasks

/// Creates a state with a package opened for quick edit and gives the folder where the project will be saved.
let private withQuickEdit (test: State -> string -> unit) =
    let directory = Directory.CreateTempSubdirectory().FullName

    try
        let temp = Directory.CreateDirectory(Path.Combine(directory, "temp")).FullName
        let target = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName
        let createFile name =
            let path = Path.Combine(temp, name)
            File.WriteAllText(path, name)
            path

        let state =
            { initialState with
                QuickEditData =
                    Some { PsarcPath = "song_p.psarc"; TempDirectory = temp; AppId = None; BuildToolVersion = None }
                Project.AudioFile = { AudioFile.Empty with Path = createFile "audio.wem" }
                Project.AlbumArtFile = Path.Combine(directory, "own cover.png")
                Project.Arrangements = [ Instrumental { testLead with XmlPath = createFile "lead.xml" } ] }

        createFile "audio.ogg" |> ignore
        test state target
    finally
        Directory.Delete(directory, recursive = true)

/// Runs the message and the ones that follow from it until the project is saved or an error occurs.
let rec private run (message: Msg) (state: State) : State =
    let newState, cmd = Main.update message state

    match message with
    | ProjectSaved _
    | ErrorOccurred _ ->
        newState
    | _ ->
        let next = TaskCompletionSource<Msg>()
        cmd |> List.iter (fun start -> start (next.TrySetResult >> ignore))
        Expect.isTrue (next.Task.Wait(TimeSpan.FromSeconds 30.)) "There is a next message"
        run next.Task.Result newState

let private save state projectFile = run (SaveProject projectFile) state

[<Tests>]
let quickEditFilesTests =
    testList "Quick Edit Files Tests" [
        testCase "Saved project still has its files after the temporary folder is deleted" <| fun _ ->
            withQuickEdit (fun state target ->
                let projectFile = Path.Combine(target, "song.rs2dlc")

                let newState = save state projectFile
                StateUtils.deleteTemporaryFilesForQuickEdit newState

                let project = DLCProject.load(projectFile).Result
                Expect.equal (File.ReadAllText project.AudioFile.Path) "audio.wem" "Audio file exists"
                Expect.equal (File.ReadAllText(Arrangement.getFile project.Arrangements[0])) "lead.xml" "Arrangement exists"
                Expect.isTrue (File.Exists(Path.Combine(target, "song files", "audio.ogg"))) "Other files were copied too"
                Expect.equal (Path.GetFullPath project.AlbumArtFile) state.Project.AlbumArtFile "File in another folder stays there")

        testCase "Files are copied only the first time" <| fun _ ->
            withQuickEdit (fun state target ->
                Expect.isTrue (QuickEditFiles.needCopying state) "Files have to be copied"

                let newState = save state (Path.Combine(target, "song.rs2dlc"))

                Expect.isFalse (QuickEditFiles.needCopying newState) "Files were copied"
                Expect.isSome newState.QuickEditData "Quick edit can still be finished")

        testCase "Project cannot be saved in the temporary folder" <| fun _ ->
            withQuickEdit (fun state _ ->
                let projectFile = Path.Combine(state.QuickEditData.Value.TempDirectory, "song.rs2dlc")

                let newState = save state projectFile

                Expect.isFalse (File.Exists projectFile) "Project was not saved"
                Expect.equal newState.Project state.Project "Project was not changed"
                Expect.notEqual newState.Modal NoModal "Error is shown")

        testCase "Existing folder is not overwritten" <| fun _ ->
            withQuickEdit (fun state target ->
                Directory.CreateDirectory(Path.Combine(target, "song files")) |> ignore

                let newDirectory =
                    QuickEditFiles.copy state.QuickEditData.Value.TempDirectory (Path.Combine(target, "song.rs2dlc"))

                Expect.equal (Path.GetFileName newDirectory) "song files 2" "Folder has a new name")

        testCase "Project opened while the files are copied is not changed" <| fun _ ->
            withQuickEdit (fun state _ ->
                let other = { state with QuickEditData = None }

                let newState, _ =
                    Main.update (QuickEditFilesCopied(state.QuickEditData.Value.TempDirectory, "new", "song.rs2dlc")) other

                Expect.equal newState.Project other.Project "Project is the same")

        testCase "Projects opened in another way are not copied" <| fun _ ->
            Expect.isFalse (QuickEditFiles.needCopying initialState) "Nothing has to be copied"
    ]
