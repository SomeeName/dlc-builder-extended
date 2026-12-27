/// The files of a package opened for quick edit are in a temporary folder that is deleted afterwards.
/// If the user saves the project, it needs its own copy of them.
module DLCBuilder.QuickEditFiles

open System
open System.IO
open Rocksmith2014.DLCProject

let private isInDirectory (directory: string) (path: string) =
    String.notEmpty path
    && path.StartsWith($"%s{directory}%c{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)

/// Changes the paths of the files in the old directory to the new one. Other files stay where they are.
let changeDirectory (oldDirectory: string) (newDirectory: string) (project: DLCProject) =
    project
    |> DLCProject.mapPaths (fun path ->
        if isInDirectory oldDirectory path then
            Path.Combine(newDirectory, Path.GetRelativePath(oldDirectory, path))
        else
            path)

/// Tells whether the project uses files in the temporary folder.
let needCopying (state: State) =
    match state.QuickEditData with
    | Some data -> changeDirectory data.TempDirectory "" state.Project <> state.Project
    | None -> false

/// Copies the files into a new folder next to the project file and returns its path.
let copy (tempDirectory: string) (projectFile: string) =
    if isInDirectory tempDirectory projectFile then
        raise <| InvalidOperationException("The project can't be saved in this temporary folder, because it will be deleted. Choose another folder.")

    let name = Path.Combine(Path.GetDirectoryName(projectFile), $"%s{Path.GetFileNameWithoutExtension(projectFile)} files")

    let newDirectory =
        Seq.initInfinite (fun i -> if i = 0 then name else $"%s{name} %i{i + 1}")
        |> Seq.find (fun path -> not (Directory.Exists(path) || File.Exists(path)))

    for file in Directory.EnumerateFiles(tempDirectory, "*", SearchOption.AllDirectories) do
        let target = Path.Combine(newDirectory, Path.GetRelativePath(tempDirectory, file))
        Directory.CreateDirectory(Path.GetDirectoryName(target)) |> ignore
        File.Copy(file, target)

    newDirectory
