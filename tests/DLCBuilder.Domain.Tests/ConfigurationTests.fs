module ConfigurationTests

open DLCBuilder
open Elmish
open Expecto
open Rocksmith2014.Audio.WemCreator
open Rocksmith2014.Common
open Rocksmith2014.DLCProject
open System
open System.IO

let private withTempFile (test: string -> Async<unit>) =
    async {
        let path = Path.Combine(Path.GetTempPath(), $"%O{Guid.NewGuid()}.json")

        try
            do! test path
        finally
            File.Delete(path)
    }

let private load path =
    Configuration.loadFrom path stringLocalizerStub |> Async.AwaitTask

let private loadText (json: string) =
    async {
        let mutable config = Configuration.Default

        do! withTempFile (fun path ->
            async {
                File.WriteAllText(path, json)
                let! loaded = load path
                config <- loaded
            })

        return config
    }

[<Tests>]
let tests =
    testList "Configuration Tests" [
        for encoder in [ BuiltInEncoder; WwiseEncoder ] do
            testAsync $"Wem encoder is saved and loaded: {encoder}" {
                do! withTempFile (fun path ->
                    async {
                        let config =
                            { Configuration.Default with
                                WemEncoder = encoder
                                WwiseConsolePath = Some "WwiseConsole.exe" }

                        do! Configuration.saveTo path config |> Async.AwaitTask
                        let! loaded = load path

                        Expect.equal loaded.WemEncoder encoder "Encoder is correct"
                        Expect.equal loaded.WwiseConsolePath config.WwiseConsolePath "Path to Wwise is kept"
                    })
            }

        testAsync "Old configuration without a wem encoder can be loaded" {
            let! config = loadText """{ "CharterName": "Charter", "WwiseConsolePath": "WwiseConsole.exe" }"""

            Expect.equal config.CharterName "Charter" "Charter name was loaded"
            Expect.equal config.WwiseConsolePath (Some "WwiseConsole.exe") "Path to Wwise was loaded"
            Expect.equal config.WemEncoder WwiseEncoder "Wwise is used"
        }

        testAsync "Unknown wem encoder is replaced with Wwise" {
            let! config = loadText """{ "CharterName": "Charter", "WemEncoder": 99 }"""

            Expect.equal config.CharterName "Charter" "Charter name was loaded"
            Expect.equal config.WemEncoder WwiseEncoder "Wwise is used"
        }

        testCase "SetWemEncoder" <| fun _ ->
            let state, _ = Main.update (EditConfig(SetWemEncoder BuiltInEncoder)) initialState

            Expect.equal state.Config.WemEncoder BuiltInEncoder "Encoder was changed"

        testCase "Notice about missing Wwise is shown only once" <| fun _ ->
            let withoutWwise =
                { initialState with Config.WwiseConsolePath = Some "does_not_exist" }

            let first = StateUtils.showWwiseNoticeOnce withoutWwise
            let second = StateUtils.showWwiseNoticeOnce { first with Modal = NoModal }

            Expect.equal first.Modal WwiseNotFoundNotice "Notice was shown"
            Expect.equal second.Modal NoModal "Notice was not shown again"

        testCase "Notice about missing Wwise is shown when files are converted" <| fun _ ->
            let audio = { AudioFile.Empty with Path = Path.GetTempFileName() }
            let instrumental = { testLead with CustomAudio = Some audio }

            let state =
                { initialState with
                    Config.WwiseConsolePath = Some "does_not_exist"
                    Project.AudioFile = audio
                    Project.AudioPreviewFile = audio
                    Project.Arrangements = [ Instrumental instrumental ]
                    SelectedArrangementIndex = 0 }

            for message in [ ConvertToWem
                             ConvertToWemCustom
                             ToolsMsg(ConvertAudioToWem [| audio.Path |]) ] do
                let newState, _ = Main.update message state

                Expect.equal newState.Modal WwiseNotFoundNotice $"Notice was shown for {message}"

            File.Delete audio.Path

        testCase "Notice about missing Wwise is shown again if an error took its place" <| fun _ ->
            let state =
                { initialState with Config.WwiseConsolePath = Some "does_not_exist" }
                |> StateUtils.showWwiseNoticeOnce

            let withError = StateUtils.showModal state (ErrorMessage("Error", None))
            let next = StateUtils.showWwiseNoticeOnce { withError with Modal = NoModal }

            Expect.equal withError.Modal (ErrorMessage("Error", None)) "Error was shown"
            Expect.equal next.Modal WwiseNotFoundNotice "Notice was shown again"

        testCase "Notice about missing Wwise is not shown if the built-in encoder is selected" <| fun _ ->
            let state =
                { initialState with
                    Config.WemEncoder = BuiltInEncoder
                    Config.WwiseConsolePath = Some "does_not_exist" }

            Expect.equal (StateUtils.showWwiseNoticeOnce state).Modal NoModal "Notice was not shown"
    ]
