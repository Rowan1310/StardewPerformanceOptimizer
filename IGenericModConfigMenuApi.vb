
Imports System
Imports StardewModdingAPI

Public Interface IGenericModConfigMenuApi

    Sub Register(
        modManifest As IManifest,
        reset As Action,
        save As Action,
        Optional titleScreenOnly As Boolean = False
    )

    Sub AddBoolOption(
        modManifest As IManifest,
        getValue As Func(Of Boolean),
        setValue As Action(Of Boolean),
        name As Func(Of String),
        Optional tooltip As Func(Of String) = Nothing,
        Optional fieldId As String = Nothing
    )

End Interface
