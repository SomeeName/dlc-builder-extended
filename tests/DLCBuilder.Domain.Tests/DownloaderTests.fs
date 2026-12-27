module DownloaderTests

open DLCBuilder
open Expecto
open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Text

/// Starts a server that sends the given number of bytes and then either closes the connection or goes silent.
let private withServer (contentLength: int) (sentBytes: int) (closeConnection: bool) (test: string -> Async<unit>) =
    async {
        use listener = new TcpListener(IPAddress.Loopback, 0)
        listener.Start()

        let serve =
            task {
                let! client = listener.AcceptTcpClientAsync()
                let stream = client.GetStream()
                let! _ = stream.ReadAsync(Array.zeroCreate<byte> 4096, 0, 4096)
                let header = $"HTTP/1.1 200 OK\r\nContent-Length: {contentLength}\r\n\r\n"
                do! stream.WriteAsync(ReadOnlyMemory(Encoding.ASCII.GetBytes header))
                do! stream.WriteAsync(ReadOnlyMemory(Array.create sentBytes 1uy))

                if closeConnection then
                    client.Close()

                return client
            }

        do! test $"http://127.0.0.1:{(listener.LocalEndpoint :?> IPEndPoint).Port}/file"
        let! client = Async.AwaitTask serve
        client.Dispose()
    }

let private withTargetFile (test: string -> Async<unit>) =
    async {
        let directory = Directory.CreateTempSubdirectory().FullName

        try
            let path = Path.Combine(directory, "file")
            File.WriteAllText(path, "old")
            do! test path
            Expect.hasLength (Directory.GetFiles directory) 1 "There are no temporary files"
        finally
            Directory.Delete(directory, recursive = true)
    }

let private download (timeout: TimeSpan) url path =
    Downloader.downloadFileWithTimeout timeout url path { Id = Guid.NewGuid(); LocString = "" }
    |> Async.AwaitTask
    |> Async.Catch

[<Tests>]
let downloaderTests =
    testList "Downloader Tests" [
        testAsync "File is downloaded and replaces the old one" {
            do! withTargetFile (fun path ->
                withServer 100_000 100_000 true (fun url ->
                    async {
                        let! result = download (TimeSpan.FromSeconds 30.) url path

                        Expect.equal result (Choice1Of2()) "Download was successful"
                        Expect.equal (FileInfo(path).Length) 100_000L "File is complete"
                    }))
        }

        testAsync "Download that gets no more data ends with an error" {
            do! withTargetFile (fun path ->
                withServer 100_000 50_000 false (fun url ->
                    async {
                        match! download (TimeSpan.FromSeconds 0.5) url path with
                        | Choice2Of2 (:? AggregateException as e) ->
                            Expect.isTrue (e.InnerException :? TimeoutException) "Error is a timeout"
                        | Choice2Of2 e ->
                            Expect.isTrue (e :? TimeoutException) "Error is a timeout"
                        | Choice1Of2 _ ->
                            failtest "Download was successful"

                        Expect.equal (File.ReadAllText path) "old" "Old file was not changed"
                    }))
        }

        testAsync "Download with a lost connection ends with an error" {
            do! withTargetFile (fun path ->
                withServer 100_000 50_000 true (fun url ->
                    async {
                        let! result = download (TimeSpan.FromSeconds 30.) url path

                        Expect.isTrue result.IsChoice2Of2 "Download failed"
                        Expect.equal (File.ReadAllText path) "old" "Old file was not changed"
                    }))
        }
    ]
