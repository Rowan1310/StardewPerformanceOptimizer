
Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Reflection
Imports HarmonyLib
Imports StardewModdingAPI
Imports StardewModdingAPI.Events
Imports StardewValley

Public Class Entry
    Inherits [Mod]

    Private Const REPORT_INTERVAL_MS As Long = 30000
    Private Const DGR_UNIQUE_ID As String = "ferdaber.DeluxeGrabberRedux"
    Private Const DGF_UNIQUE_ID As String = "Rafia.DeluxeGrabberFix"

    Private Shared _config As OptimizerConfig
    Private Shared _harmony As Harmony
    Private Shared _reportWatch As Stopwatch
    Private Shared _resolutionLogged As Boolean

    Private Shared _lastDrawTimestamp As Long
    Private Shared _dgrGrabAtLocation As Func(Of GameLocation, Boolean)

    ' DGR diagnostics.
    Private Shared _dgrEventsQueued As Long
    Private Shared _dgrLocationsProcessed As Long
    Private Shared _dgrQueueHighWater As Long
    Private Shared _dgrProcessSamples As Long
    Private Shared _dgrProcessTotalMs As Double
    Private Shared _dgrProcessMaxMs As Double

    Private Shared ReadOnly _pendingLocations As New Queue(Of GameLocation)
    Private Shared ReadOnly _pendingSet As New HashSet(Of GameLocation)

    Private _gc0Start As Integer
    Private _gc1Start As Integer
    Private _gc2Start As Integer

    Private Shared _updateSamples As Long
    Private Shared _drawSamples As Long
    Private Shared _frameSamples As Long

    Private Shared _updateTotalMs As Double
    Private Shared _drawTotalMs As Double
    Private Shared _frameTotalMs As Double

    Private Shared _updateMaxMs As Double
    Private Shared _drawMaxMs As Double
    Private Shared _frameMaxMs As Double

    Private Shared _frameOver33 As Long
    Private Shared _frameOver50 As Long
    Private Shared _frameOver100 As Long

    ' DGF profiling.
    Private Shared _dgfUpdateSamples As Long
    Private Shared _dgfUpdateTotalMs As Double
    Private Shared _dgfUpdateMaxMs As Double
    Private Shared _dgfUpdateOver16 As Long
    Private Shared _dgfUpdateOver33 As Long

    Private Shared _dgfDirtyQueueTotal As Long
    Private Shared _dgfMachineQueueTotal As Long
    Private Shared _dgfPlacementQueueTotal As Long
    Private Shared _dgfQueueSamples As Long
    Private Shared _dgfQueueHighWater As Long

    Private Class DgfUpdateState
        Public StartedAt As Long

        Public DirtySet As HashSet(Of GameLocation)
        Public MachineReadySet As HashSet(Of GameLocation)
        Public PlacementSet As HashSet(Of GameLocation)

        Public DirtySnapshot As List(Of GameLocation)
        Public MachineReadySnapshot As List(Of GameLocation)
        Public PlacementSnapshot As List(Of GameLocation)

        Public SelectedKind As Integer
        Public SelectedLocation As GameLocation
        Public BatchingApplied As Boolean

        Public DirtyCount As Integer
        Public MachineReadyCount As Integer
        Public PlacementCount As Integer
    End Class

    Public Overrides Sub Entry(helper As IModHelper)

        _config = helper.ReadConfig(Of OptimizerConfig)()

        _harmony = New Harmony("Custom.StardewPerformanceOptimizer")
        _reportWatch = Stopwatch.StartNew()

        ResetGCStatistics()
        InstallProfilerPatches()

        AddHandler helper.Events.GameLoop.UpdateTicked,
            AddressOf OnUpdateTicked

        AddHandler helper.Events.GameLoop.GameLaunched,
            AddressOf OnGameLaunched

        Monitor.Log(
            "Stardew Performance Optimizer 4.2.0 initialized.",
            LogLevel.Info
        )

    End Sub

    Private Sub OnGameLaunched(
        sender As Object,
        e As GameLaunchedEventArgs
    )

        RegisterGMCM()
        InstallDGRBatching()
        InstallDGFProfiler()

    End Sub

    ' ==========================================
    ' GMCM
    ' ==========================================

    Private Sub RegisterGMCM()

        Try

            Dim api = Helper.ModRegistry.GetApi(Of IGenericModConfigMenuApi)(
                "spacechase0.GenericModConfigMenu"
            )

            If api Is Nothing Then

                Monitor.Log(
                    "GMCM not found. Config.json will still work.",
                    LogLevel.Info
                )

                Return

            End If

            api.Register(
                ModManifest,
                Sub()
                    _config = New OptimizerConfig()
                End Sub,
                Sub()
                    Helper.WriteConfig(_config)
                End Sub
            )

            api.AddBoolOption(
                ModManifest,
                Function() _config.PerformanceMode,
                Sub(value) _config.PerformanceMode = value,
                Function() "Performance Mode",
                Function() "Enable the low-overhead compatibility optimizations."
            )

            api.AddBoolOption(
                ModManifest,
                Function() _config.BatchDeluxeGrabberEvents,
                Sub(value) _config.BatchDeluxeGrabberEvents = value,
                Function() "Batch Deluxe Grabber Events",
                Function() "Limit queued location processing for Deluxe Grabber Redux and Deluxe Grabber Fix."
            )

            Monitor.Log(
                "GMCM options registered.",
                LogLevel.Info
            )

        Catch ex As Exception

            Monitor.Log(
                "GMCM registration failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    ' ==========================================
    ' GAME PROFILER
    ' ==========================================

    Private Sub InstallProfilerPatches()

        Try

            Dim updateMethod As MethodBase =
                AccessTools.Method(
                    GetType(Game1),
                    "Update",
                    New Type() {
                        GetType(Microsoft.Xna.Framework.GameTime)
                    }
                )

            Dim updatePrefix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(UpdatePrefix))

            Dim updatePostfix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(UpdatePostfix))

            If updateMethod IsNot Nothing AndAlso
               updatePrefix IsNot Nothing AndAlso
               updatePostfix IsNot Nothing Then

                _harmony.Patch(
                    updateMethod,
                    New HarmonyMethod(updatePrefix),
                    New HarmonyMethod(updatePostfix)
                )

                Monitor.Log("Update profiler installed.", LogLevel.Info)

            Else

                Monitor.Log(
                    "Update profiler target or handlers not found.",
                    LogLevel.Warn
                )

            End If

        Catch ex As Exception

            Monitor.Log(
                "Update profiler installation failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

        Try

            Dim drawMethod As MethodBase =
                AccessTools.Method(
                    GetType(Game1),
                    "Draw",
                    New Type() {
                        GetType(Microsoft.Xna.Framework.GameTime)
                    }
                )

            Dim drawPrefix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(DrawPrefix))

            Dim drawPostfix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(DrawPostfix))

            If drawMethod IsNot Nothing AndAlso
               drawPrefix IsNot Nothing AndAlso
               drawPostfix IsNot Nothing Then

                _harmony.Patch(
                    drawMethod,
                    New HarmonyMethod(drawPrefix),
                    New HarmonyMethod(drawPostfix)
                )

                Monitor.Log("Draw profiler installed.", LogLevel.Info)

            Else

                Monitor.Log(
                    "Draw profiler target or handlers not found.",
                    LogLevel.Warn
                )

            End If

        Catch ex As Exception

            Monitor.Log(
                "Draw profiler installation failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    Private Shared Sub UpdatePrefix(ByRef __state As Long)

        __state = Stopwatch.GetTimestamp()

    End Sub

    Private Shared Sub UpdatePostfix(__state As Long)

        If __state <= 0 Then Return

        Dim elapsed As Double =
            (Stopwatch.GetTimestamp() - __state) *
            1000.0 / Stopwatch.Frequency

        If elapsed <= 0 Then Return

        _updateSamples += 1
        _updateTotalMs += elapsed

        If elapsed > _updateMaxMs Then
            _updateMaxMs = elapsed
        End If

    End Sub

    Private Shared Sub DrawPrefix(ByRef __state As Long)

        Dim now As Long = Stopwatch.GetTimestamp()

        __state = now

        If _lastDrawTimestamp > 0 Then

            Dim frameMs As Double =
                (now - _lastDrawTimestamp) *
                1000.0 / Stopwatch.Frequency

            RecordFrame(frameMs)

        End If

        _lastDrawTimestamp = now

    End Sub

    Private Shared Sub DrawPostfix(__state As Long)

        If __state <= 0 Then Return

        Dim elapsed As Double =
            (Stopwatch.GetTimestamp() - __state) *
            1000.0 / Stopwatch.Frequency

        If elapsed <= 0 Then Return

        _drawSamples += 1
        _drawTotalMs += elapsed

        If elapsed > _drawMaxMs Then
            _drawMaxMs = elapsed
        End If

    End Sub

    Private Shared Sub RecordFrame(frameMs As Double)

        If frameMs <= 0 Then Return

        _frameSamples += 1
        _frameTotalMs += frameMs

        If frameMs > _frameMaxMs Then
            _frameMaxMs = frameMs
        End If

        If frameMs >= 33.33 Then
            _frameOver33 += 1
        End If

        If frameMs >= 50 Then
            _frameOver50 += 1
        End If

        If frameMs >= 100 Then
            _frameOver100 += 1
        End If

    End Sub

    ' ==========================================
    ' DELUXE GRABBER FIX
    ' ==========================================

    Private Sub InstallDGFProfiler()

        If Not Helper.ModRegistry.IsLoaded(DGF_UNIQUE_ID) Then

            Monitor.Log(
                "Deluxe Grabber Fix not found. Mod-specific optimization skipped.",
                LogLevel.Info
            )

            Return

        End If

        Try

            Dim dgfType As Type =
                AccessTools.TypeByName("DeluxeGrabberFix.ModEntry")

            If dgfType Is Nothing Then

                Monitor.Log(
                    "Deluxe Grabber Fix detected, but entry type was not found.",
                    LogLevel.Warn
                )

                Return

            End If

            Dim target As MethodBase =
                AccessTools.Method(dgfType, "OnUpdateTicked")

            If target Is Nothing Then

                Monitor.Log(
                    "Deluxe Grabber Fix OnUpdateTicked was not found.",
                    LogLevel.Warn
                )

                Return

            End If

            Dim prefix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(DgfUpdatePrefix))

            Dim postfix As MethodInfo =
                AccessTools.Method(GetType(Entry), NameOf(DgfUpdatePostfix))

            If prefix Is Nothing OrElse postfix Is Nothing Then

                Monitor.Log(
                    "DGF batching handlers were not found.",
                    LogLevel.Warn
                )

                Return

            End If

            _harmony.Patch(
                target,
                New HarmonyMethod(prefix),
                New HarmonyMethod(postfix)
            )

            Monitor.Log(
                "Deluxe Grabber Fix queue batching and profiler installed.",
                LogLevel.Info
            )

        Catch ex As Exception

            Monitor.Log(
                "Deluxe Grabber Fix optimization failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    Private Shared Sub DgfUpdatePrefix(
        __instance As Object,
        ByRef __state As DgfUpdateState
    )

        Dim state As New DgfUpdateState()

        state.StartedAt = Stopwatch.GetTimestamp()
        __state = state

        If _config Is Nothing Then Return

        If Not _config.PerformanceMode OrElse
           Not _config.BatchDeluxeGrabberEvents Then

            Return

        End If

        Try

            Dim instanceType As Type = __instance.GetType()

            Dim dirtyField As FieldInfo =
                AccessTools.Field(instanceType, "_dirtyLocations")

            Dim machineReadyField As FieldInfo =
                AccessTools.Field(instanceType, "_machineReadyLocations")

            Dim placementField As FieldInfo =
                AccessTools.Field(instanceType, "_placementGrabLocations")

            If dirtyField Is Nothing OrElse
               machineReadyField Is Nothing OrElse
               placementField Is Nothing Then

                Return

            End If

            state.DirtySet =
                TryCast(
                    dirtyField.GetValue(__instance),
                    HashSet(Of GameLocation)
                )

            state.MachineReadySet =
                TryCast(
                    machineReadyField.GetValue(__instance),
                    HashSet(Of GameLocation)
                )

            state.PlacementSet =
                TryCast(
                    placementField.GetValue(__instance),
                    HashSet(Of GameLocation)
                )

            If state.DirtySet Is Nothing OrElse
               state.MachineReadySet Is Nothing OrElse
               state.PlacementSet Is Nothing Then

                Return

            End If

            state.DirtySnapshot =
                New List(Of GameLocation)(state.DirtySet)

            state.MachineReadySnapshot =
                New List(Of GameLocation)(state.MachineReadySet)

            state.PlacementSnapshot =
                New List(Of GameLocation)(state.PlacementSet)

            state.DirtyCount = state.DirtySnapshot.Count
            state.MachineReadyCount = state.MachineReadySnapshot.Count
            state.PlacementCount = state.PlacementSnapshot.Count

            _dgfQueueSamples += 1
            _dgfDirtyQueueTotal += state.DirtyCount
            _dgfMachineQueueTotal += state.MachineReadyCount
            _dgfPlacementQueueTotal += state.PlacementCount

            Dim queueTotal As Long =
                CLng(state.DirtyCount) +
                CLng(state.MachineReadyCount) +
                CLng(state.PlacementCount)

            If queueTotal > _dgfQueueHighWater Then
                _dgfQueueHighWater = queueTotal
            End If

            If state.DirtyCount = 0 AndAlso
               state.MachineReadyCount = 0 AndAlso
               state.PlacementCount = 0 Then

                Return

            End If

            ' Preserve DGF processing priority:
            ' 1. Placement
            ' 2. Machine ready
            ' 3. Dirty locations

            If state.PlacementSnapshot.Count > 0 Then

                state.SelectedKind = 1
                state.SelectedLocation = state.PlacementSnapshot(0)

            ElseIf state.MachineReadySnapshot.Count > 0 Then

                state.SelectedKind = 2
                state.SelectedLocation = state.MachineReadySnapshot(0)

            ElseIf state.DirtySnapshot.Count > 0 Then

                state.SelectedKind = 3
                state.SelectedLocation = state.DirtySnapshot(0)

            End If

            If state.SelectedLocation Is Nothing Then Return

            state.DirtySet.Clear()
            state.MachineReadySet.Clear()
            state.PlacementSet.Clear()

            Select Case state.SelectedKind

                Case 1
                    state.PlacementSet.Add(state.SelectedLocation)

                Case 2
                    state.MachineReadySet.Add(state.SelectedLocation)

                Case 3
                    state.DirtySet.Add(state.SelectedLocation)

            End Select

            state.BatchingApplied = True

        Catch ex As Exception

            RestoreDgfQueues(state, True)
            state.BatchingApplied = False

        End Try

    End Sub

    Private Shared Sub DgfUpdatePostfix(
        __state As DgfUpdateState
    )

        If __state Is Nothing Then Return

        If __state.BatchingApplied Then
            RestoreDgfQueues(__state, False)
        End If

        If __state.StartedAt <= 0 Then Return

        Dim elapsed As Double =
            (Stopwatch.GetTimestamp() - __state.StartedAt) *
            1000.0 / Stopwatch.Frequency

        If elapsed <= 0 Then Return

        _dgfUpdateSamples += 1
        _dgfUpdateTotalMs += elapsed

        If elapsed > _dgfUpdateMaxMs Then
            _dgfUpdateMaxMs = elapsed
        End If

        If elapsed >= 16.67 Then
            _dgfUpdateOver16 += 1
        End If

        If elapsed >= 33.33 Then
            _dgfUpdateOver33 += 1
        End If

    End Sub

    Private Shared Sub RestoreDgfQueues(
        state As DgfUpdateState,
        restoreSelected As Boolean
    )

        If state Is Nothing Then Return

        Try

            If state.DirtySet IsNot Nothing AndAlso
               state.DirtySnapshot IsNot Nothing Then

                For Each location As GameLocation In state.DirtySnapshot

                    If location Is Nothing Then Continue For

                    If Not restoreSelected AndAlso
                       state.SelectedKind = 3 AndAlso
                       location Is state.SelectedLocation Then

                        Continue For

                    End If

                    state.DirtySet.Add(location)

                Next

            End If

            If state.MachineReadySet IsNot Nothing AndAlso
               state.MachineReadySnapshot IsNot Nothing Then

                For Each location As GameLocation In state.MachineReadySnapshot

                    If location Is Nothing Then Continue For

                    If Not restoreSelected AndAlso
                       state.SelectedKind = 2 AndAlso
                       location Is state.SelectedLocation Then

                        Continue For

                    End If

                    state.MachineReadySet.Add(location)

                Next

            End If

            If state.PlacementSet IsNot Nothing AndAlso
               state.PlacementSnapshot IsNot Nothing Then

                For Each location As GameLocation In state.PlacementSnapshot

                    If location Is Nothing Then Continue For

                    If Not restoreSelected AndAlso
                       state.SelectedKind = 1 AndAlso
                       location Is state.SelectedLocation Then

                        Continue For

                    End If

                    state.PlacementSet.Add(location)

                Next

            End If

        Catch
            ' Do not allow restoration errors to crash the game.
        End Try

    End Sub

    ' ==========================================
    ' DELUXE GRABBER REDUX
    ' ==========================================

    Private Sub InstallDGRBatching()

        If Not Helper.ModRegistry.IsLoaded(DGR_UNIQUE_ID) Then

            Monitor.Log(
                "Deluxe Grabber Redux not found. Compatibility batching skipped.",
                LogLevel.Info
            )

            Return

        End If

        Try

            Dim dgrType As Type =
                AccessTools.TypeByName("DeluxeGrabberRedux.ModEntry")

            If dgrType Is Nothing Then

                Monitor.Log("DGR entry type not found.", LogLevel.Warn)
                Return

            End If

            Dim target As MethodBase =
                AccessTools.Method(dgrType, "OnObjectListChanged")

            If target Is Nothing Then

                Monitor.Log(
                    "DGR object-change handler not found.",
                    LogLevel.Warn
                )

                Return

            End If

            _harmony.Patch(
                target,
                New HarmonyMethod(
                    GetType(Entry),
                    NameOf(DgrObjectListChangedPrefix)
                )
            )

            Monitor.Log(
                "Deluxe Grabber Redux event batching installed.",
                LogLevel.Info
            )

        Catch ex As Exception

            Monitor.Log(
                "DGR compatibility patch failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    Private Shared Function DgrObjectListChangedPrefix(
        __instance As Object,
        e As ObjectListChangedEventArgs
    ) As Boolean

        If _config Is Nothing Then Return True

        If Not _config.PerformanceMode OrElse
           Not _config.BatchDeluxeGrabberEvents Then

            Return True

        End If

        Try

            If _dgrGrabAtLocation Is Nothing Then

                Dim method As MethodInfo =
                    AccessTools.Method(
                        __instance.GetType(),
                        "GrabAtLocation",
                        New Type() {GetType(GameLocation)}
                    )

                If method Is Nothing Then Return True

                _dgrGrabAtLocation =
                    CType(
                        [Delegate].CreateDelegate(
                            GetType(Func(Of GameLocation, Boolean)),
                            __instance,
                            method
                        ),
                        Func(Of GameLocation, Boolean)
                    )

            End If

            If e Is Nothing OrElse e.Location Is Nothing Then
                Return True
            End If

            If _pendingSet.Add(e.Location) Then

                _pendingLocations.Enqueue(e.Location)
                _dgrEventsQueued += 1

                If _pendingLocations.Count > _dgrQueueHighWater Then
                    _dgrQueueHighWater = _pendingLocations.Count
                End If

            End If

            Return False

        Catch ex As Exception

            Return True

        End Try

    End Function

    Private Sub ProcessPendingDGRLocation()

        If _pendingLocations.Count = 0 Then Return
        If _dgrGrabAtLocation Is Nothing Then Return

        Dim location As GameLocation =
            _pendingLocations.Dequeue()

        _pendingSet.Remove(location)

        Dim startedAt As Long = Stopwatch.GetTimestamp()

        Try

            _dgrGrabAtLocation.Invoke(location)
            _dgrLocationsProcessed += 1

        Catch ex As Exception

            Monitor.Log(
                "DGR queued processing failed: " & ex.Message,
                LogLevel.Warn
            )

        Finally

            Dim elapsed As Double =
                (Stopwatch.GetTimestamp() - startedAt) *
                1000.0 / Stopwatch.Frequency

            If elapsed > 0 Then

                _dgrProcessSamples += 1
                _dgrProcessTotalMs += elapsed

                If elapsed > _dgrProcessMaxMs Then
                    _dgrProcessMaxMs = elapsed
                End If

            End If

        End Try

    End Sub

    ' ==========================================
    ' UPDATE TICK
    ' ==========================================

    Private Sub OnUpdateTicked(
        sender As Object,
        e As UpdateTickedEventArgs
    )

        If Not _resolutionLogged Then
            LogResolutionInfo()
        End If

        ProcessPendingDGRLocation()

        If _reportWatch.ElapsedMilliseconds >= REPORT_INTERVAL_MS Then

            ReportPerformance()
            ResetStatistics()

        End If

    End Sub

    ' ==========================================
    ' RESOLUTION DIAGNOSTIC
    ' ==========================================

    Private Sub LogResolutionInfo()

        Try

            Dim graphicsObject As Object =
                ReadStaticMemberValue(GetType(Game1), "graphics")

            If graphicsObject Is Nothing Then Return

            Dim preferredWidth As Integer =
                ReadIntegerMember(graphicsObject, "PreferredBackBufferWidth")

            Dim preferredHeight As Integer =
                ReadIntegerMember(graphicsObject, "PreferredBackBufferHeight")

            Dim graphicsDevice As Object =
                ReadMemberValue(graphicsObject, "GraphicsDevice")

            Dim presentation As Object = Nothing

            If graphicsDevice IsNot Nothing Then
                presentation =
                    ReadMemberValue(graphicsDevice, "PresentationParameters")
            End If

            Dim actualWidth As Integer = 0
            Dim actualHeight As Integer = 0

            If presentation IsNot Nothing Then
                actualWidth =
                    ReadIntegerMember(presentation, "BackBufferWidth")

                actualHeight =
                    ReadIntegerMember(presentation, "BackBufferHeight")
            End If

            Dim viewport As Object =
                ReadStaticMemberValue(GetType(Game1), "viewport")

            Dim viewportWidth As Integer = 0
            Dim viewportHeight As Integer = 0

            If viewport IsNot Nothing Then
                viewportWidth = ReadIntegerMember(viewport, "Width")
                viewportHeight = ReadIntegerMember(viewport, "Height")
            End If

            If actualWidth <= 0 OrElse actualHeight <= 0 Then Return

            Monitor.Log(
                String.Format(
                    "RESOLUTION DIAGNOSTIC | Preferred: {0}x{1} | Actual backbuffer: {2}x{3} | Game viewport: {4}x{5}",
                    preferredWidth,
                    preferredHeight,
                    actualWidth,
                    actualHeight,
                    viewportWidth,
                    viewportHeight
                ),
                LogLevel.Info
            )

            _resolutionLogged = True

        Catch ex As Exception

            Monitor.Log(
                "Resolution diagnostic failed: " & ex.Message,
                LogLevel.Warn
            )

            _resolutionLogged = True

        End Try

    End Sub

    Private Shared Function ReadMemberValue(
        instance As Object,
        memberName As String
    ) As Object

        If instance Is Nothing Then Return Nothing

        Dim flags As BindingFlags =
            BindingFlags.Instance Or
            BindingFlags.Public Or
            BindingFlags.NonPublic

        Dim memberType As Type = instance.GetType()

        Dim propertyInfo As PropertyInfo =
            memberType.GetProperty(memberName, flags)

        If propertyInfo IsNot Nothing Then
            Return propertyInfo.GetValue(instance, Nothing)
        End If

        Dim fieldInfo As FieldInfo =
            memberType.GetField(memberName, flags)

        If fieldInfo IsNot Nothing Then
            Return fieldInfo.GetValue(instance)
        End If

        Return Nothing

    End Function

    Private Shared Function ReadStaticMemberValue(
        targetType As Type,
        memberName As String
    ) As Object

        If targetType Is Nothing Then Return Nothing

        Dim flags As BindingFlags =
            BindingFlags.Static Or
            BindingFlags.Public Or
            BindingFlags.NonPublic

        Dim propertyInfo As PropertyInfo =
            targetType.GetProperty(memberName, flags)

        If propertyInfo IsNot Nothing Then
            Return propertyInfo.GetValue(Nothing, Nothing)
        End If

        Dim fieldInfo As FieldInfo =
            targetType.GetField(memberName, flags)

        If fieldInfo IsNot Nothing Then
            Return fieldInfo.GetValue(Nothing)
        End If

        Return Nothing

    End Function

    Private Shared Function ReadIntegerMember(
        instance As Object,
        memberName As String
    ) As Integer

        Dim value As Object =
            ReadMemberValue(instance, memberName)

        If value Is Nothing Then Return 0

        Return Convert.ToInt32(value)

    End Function

    ' ==========================================
    ' PERFORMANCE REPORT
    ' ==========================================

    Private Sub ReportPerformance()

        Dim updateAverage As Double = 0
        Dim drawAverage As Double = 0
        Dim frameAverage As Double = 0
        Dim dgfAverage As Double = 0
        Dim dgrProcessAverage As Double = 0

        Dim dgfDirtyAverage As Double = 0
        Dim dgfMachineAverage As Double = 0
        Dim dgfPlacementAverage As Double = 0

        If _dgrProcessSamples > 0 Then
            dgrProcessAverage =
                _dgrProcessTotalMs / _dgrProcessSamples
        End If

        If _dgfQueueSamples > 0 Then

            dgfDirtyAverage =
                CDbl(_dgfDirtyQueueTotal) / _dgfQueueSamples

            dgfMachineAverage =
                CDbl(_dgfMachineQueueTotal) / _dgfQueueSamples

            dgfPlacementAverage =
                CDbl(_dgfPlacementQueueTotal) / _dgfQueueSamples

        End If

        If _updateSamples > 0 Then
            updateAverage = _updateTotalMs / _updateSamples
        End If

        If _drawSamples > 0 Then
            drawAverage = _drawTotalMs / _drawSamples
        End If

        If _frameSamples > 0 Then
            frameAverage = _frameTotalMs / _frameSamples
        End If

        If _dgfUpdateSamples > 0 Then
            dgfAverage =
                _dgfUpdateTotalMs / _dgfUpdateSamples
        End If

        Dim memoryMB As Double =
            GC.GetTotalMemory(False) / 1024.0 / 1024.0

        Dim gc0 As Integer =
            GC.CollectionCount(0) - _gc0Start

        Dim gc1 As Integer =
            GC.CollectionCount(1) - _gc1Start

        Dim gc2 As Integer =
            GC.CollectionCount(2) - _gc2Start

        Monitor.Log(
            "========== PERFORMANCE REPORT V4.2 ==========",
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "UPDATE | Samples: {0} | Avg: {1:F2} ms | Max: {2:F2} ms",
                _updateSamples,
                updateAverage,
                _updateMaxMs
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "DRAW | Samples: {0} | Avg: {1:F2} ms | Max: {2:F2} ms",
                _drawSamples,
                drawAverage,
                _drawMaxMs
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "FRAME INTERVAL | Samples: {0} | Avg: {1:F2} ms | Max: {2:F2} ms",
                _frameSamples,
                frameAverage,
                _frameMaxMs
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "FRAME STUTTERS | >=33ms: {0} | >=50ms: {1} | >=100ms: {2}",
                _frameOver33,
                _frameOver50,
                _frameOver100
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "MEMORY | Managed: {0:F1} MB | GC: {1}/{2}/{3}",
                memoryMB,
                gc0,
                gc1,
                gc2
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "DGR QUEUE | Pending: {0} | High water: {1} | Events queued: {2} | Locations processed: {3}",
                _pendingLocations.Count,
                _dgrQueueHighWater,
                _dgrEventsQueued,
                _dgrLocationsProcessed
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "DGR PROCESS | Samples: {0} | Avg: {1:F3} ms | Max: {2:F2} ms",
                _dgrProcessSamples,
                dgrProcessAverage,
                _dgrProcessMaxMs
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "DGF QUEUES | Samples: {0} | Dirty avg: {1:F2} | Machine-ready avg: {2:F2} | Placement avg: {3:F2} | Total high water: {4}",
                _dgfQueueSamples,
                dgfDirtyAverage,
                dgfMachineAverage,
                dgfPlacementAverage,
                _dgfQueueHighWater
            ),
            LogLevel.Info
        )

        Monitor.Log(
            String.Format(
                "DELUXE GRABBER FIX UPDATE | Samples: {0} | Avg: {1:F3} ms | Max: {2:F2} ms | >=16.67ms: {3} | >=33.33ms: {4}",
                _dgfUpdateSamples,
                dgfAverage,
                _dgfUpdateMaxMs,
                _dgfUpdateOver16,
                _dgfUpdateOver33
            ),
            LogLevel.Info
        )

        Monitor.Log(
            "==============================================",
            LogLevel.Info
        )

    End Sub

    ' ==========================================
    ' RESET
    ' ==========================================

    Private Sub ResetGCStatistics()

        _gc0Start = GC.CollectionCount(0)
        _gc1Start = GC.CollectionCount(1)
        _gc2Start = GC.CollectionCount(2)

    End Sub

    Private Sub ResetStatistics()

        _updateSamples = 0
        _drawSamples = 0
        _frameSamples = 0

        _updateTotalMs = 0
        _drawTotalMs = 0
        _frameTotalMs = 0

        _updateMaxMs = 0
        _drawMaxMs = 0
        _frameMaxMs = 0

        _frameOver33 = 0
        _frameOver50 = 0
        _frameOver100 = 0

        _dgfUpdateSamples = 0
        _dgfUpdateTotalMs = 0
        _dgfUpdateMaxMs = 0
        _dgfUpdateOver16 = 0
        _dgfUpdateOver33 = 0

        _dgfDirtyQueueTotal = 0
        _dgfMachineQueueTotal = 0
        _dgfPlacementQueueTotal = 0
        _dgfQueueSamples = 0
        _dgfQueueHighWater = 0

        _dgrEventsQueued = 0
        _dgrLocationsProcessed = 0
        _dgrQueueHighWater = _pendingLocations.Count
        _dgrProcessSamples = 0
        _dgrProcessTotalMs = 0
        _dgrProcessMaxMs = 0

        ResetGCStatistics()
        _reportWatch.Restart()

    End Sub

End Class
