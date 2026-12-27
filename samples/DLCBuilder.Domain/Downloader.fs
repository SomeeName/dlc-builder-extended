module DLCBuilder.Downloader

open System
open System.IO
open System.Net.Http
open System.Threading

let ToneDBUrl = "https://github.com/iminashi/tones/raw/main/official.db"

/// How long to wait for more data before the download is given up.
let private readTimeout = TimeSpan.FromSeconds(30.)

let private reportProgress =
    (ProgressReporters.DownloadFile :> IProgress<DownloadId * float>).Report

let private copyWithProgress (timeout: TimeSpan) (response: HttpResponseMessage) (targetPath: string) (id: DownloadId) =
    backgroundTask {
        use! stream = response.Content.ReadAsStreamAsync()
        use file = File.Create(targetPath)
        use cancellation = new CancellationTokenSource()

        let contentLength = response.Content.Headers.ContentLength |> Option.ofNullable
        let buffer = Array.zeroCreate<byte> 8192
        let mutable reads = 0
        let mutable totalRead = 0L
        let mutable isFinished = false

        if contentLength.IsNone then
            reportProgress (id, -1.)

        try
            while not isFinished do
                cancellation.CancelAfter(timeout)
                let! bytesRead = stream.ReadAsync(buffer, 0, buffer.Length, cancellation.Token)

                if bytesRead = 0 then
                    isFinished <- true
                else
                    match contentLength with
                    | Some length when reads % 15 = 0 ->
                        reportProgress (id, float totalRead / float length * 100.)
                    | _ ->
                        ()

                    do! file.WriteAsync(buffer, 0, bytesRead)
                    reads <- reads + 1
                    totalRead <- totalRead + int64 bytesRead
        with :? OperationCanceledException ->
            raise <| TimeoutException("The download stopped. Check your internet connection and try again.")
    }

/// Downloads a file. The target file is only created or replaced when the download is complete.
let downloadFileWithTimeout (timeout: TimeSpan) (url: string) (targetPath: string) (id: DownloadId) =
    backgroundTask {
        use client = new HttpClient()
        use! response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
        response.EnsureSuccessStatusCode() |> ignore

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)) |> ignore
        let tempPath = $"%s{targetPath}.%O{Guid.NewGuid()}.tmp"

        try
            do! copyWithProgress timeout response tempPath id
            File.Move(tempPath, targetPath, overwrite = true)
        finally
            File.Delete(tempPath)
    }

let downloadFile = downloadFileWithTimeout readTimeout
