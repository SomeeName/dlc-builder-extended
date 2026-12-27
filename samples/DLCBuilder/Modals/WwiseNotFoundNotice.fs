module DLCBuilder.Views.WwiseNotFoundNotice

open Avalonia.Controls
open Avalonia.Controls.Shapes
open Avalonia.FuncUI
open Avalonia.FuncUI.DSL
open Avalonia.Layout
open Avalonia.Media
open DLCBuilder
open Rocksmith2014.Audio.WemCreator

let private closeModal dispatch = CloseModal ModalCloseMethod.UIButton |> dispatch

let private button key onClick =
    Button.create [
        Button.fontSize 16.
        Button.padding (20., 10.)
        Button.content (translate key)
        Button.onClick (fun _ -> onClick ())
    ]

let view dispatch =
    StackPanel.create [
        StackPanel.spacing 8.
        StackPanel.maxWidth 620.
        StackPanel.children [
            StackPanel.create [
                StackPanel.orientation Orientation.Horizontal
                StackPanel.horizontalAlignment HorizontalAlignment.Center
                StackPanel.children [
                    Path.create [
                        Path.fill Brushes.Gray
                        Path.data Media.Icons.help
                        Path.verticalAlignment VerticalAlignment.Center
                        Path.margin (0., 0., 10., 0.)
                    ]
                    locText "WwiseNotFound" [
                        TextBlock.fontSize 18.
                    ]
                ]
            ]

            TextBlock.create [
                TextBlock.fontSize 16.
                TextBlock.margin 10.
                TextBlock.textWrapping TextWrapping.Wrap
                TextBlock.text (translate "WwiseNotFoundNotice")
            ]

            StackPanel.create [
                StackPanel.orientation Orientation.Horizontal
                StackPanel.horizontalAlignment HorizontalAlignment.Center
                StackPanel.spacing 8.
                StackPanel.children [
                    button "SetWwisePath" (fun () ->
                        Some FocusedSetting.WwiseConsolePath |> ConfigEditor |> ShowModal |> dispatch)

                    button "AlwaysUseBuiltInEncoder" (fun () ->
                        SetWemEncoder BuiltInEncoder |> EditConfig |> dispatch
                        closeModal dispatch)

                    button "OK" (fun () -> closeModal dispatch)
                ]
            ]
        ]
    ] |> generalize
