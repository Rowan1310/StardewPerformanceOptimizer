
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

    Private Shared _lastDrawTimestamp As Long
    Private Shared _dgrGrabAtLocation As Func(Of GameLocation, Boolean)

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

    ' Deluxe Grabber Fix profiling.
    ' Diagnostic only: does not modify grabber behavior.
    Private Shared _dgfUpdateSamples As Long
    Private Shared _dgfUpdateTotalMs As Double
    Private Shared _dgfUpdateMaxMs As Double
    Private Shared _dgfUpdateOver16 As Long
    Private Shared _dgfUpdateOver33 As Long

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
            "Stardew Performance Optimizer 4.0.0 initialized.",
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
                Function() "Batch Deluxe Grabber Redux Events",
                Function() "Coalesce repeated object-change scans. Processing may be delayed by a game tick."
            )

            Monitor.Log("GMCM options registered.", LogLevel.Info)

        Catch ex As Exception

            Monitor.Log(
                "GMCM registration failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    ' ==========================================
    ' PROFILER PATCHES
    ' ==========================================

    Private Sub InstallProfilerPatches()

        ' ======================================
        ' GAME UPDATE PROFILER
        ' ======================================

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
                AccessTools.Method(
                    GetType(Entry),
                    NameOf(UpdatePrefix)
                )

            Dim updatePostfix As MethodInfo =
                AccessTools.Method(
                    GetType(Entry),
                    NameOf(UpdatePostfix)
                )

            If updateMethod IsNot Nothing AndAlso
               updatePrefix IsNot Nothing AndAlso
               updatePostfix IsNot Nothing Then

                _harmony.Patch(
                    updateMethod,
                    New HarmonyMethod(updatePrefix),
                    New HarmonyMethod(updatePostfix)
                )

                Monitor.Log(
                    "Update profiler installed.",
                    LogLevel.Info
                )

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

        ' ======================================
        ' GAME DRAW PROFILER
        ' ======================================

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
                AccessTools.Method(
                    GetType(Entry),
                    NameOf(DrawPrefix)
                )

            Dim drawPostfix As MethodInfo =
                AccessTools.Method(
                    GetType(Entry),
                    NameOf(DrawPostfix)
                )

            If drawMethod IsNot Nothing AndAlso
               drawPrefix IsNot Nothing AndAlso
               drawPostfix IsNot Nothing Then

                _harmony.Patch(
                    drawMethod,
                    New HarmonyMethod(drawPrefix),
                    New HarmonyMethod(drawPostfix)
                )

                Monitor.Log(
                    "Draw profiler installed.",
                    LogLevel.Info
                )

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
    ' DELUXE GRABBER FIX PROFILER
    ' ==========================================

    Private Sub InstallDGFProfiler()

        If Not Helper.ModRegistry.IsLoaded(DGF_UNIQUE_ID) Then

            Monitor.Log(
                "Deluxe Grabber Fix not found. Mod-specific profiling skipped.",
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

            _harmony.Patch(
                target,
                New HarmonyMethod(
                    GetType(Entry),
                    NameOf(DgfUpdatePrefix)
                ),
                New HarmonyMethod(
                    GetType(Entry),
                    NameOf(DgfUpdatePostfix)
                )
            )

            Monitor.Log(
                "Deluxe Grabber Fix profiler installed. Grabber behavior unchanged.",
                LogLevel.Info
            )

        Catch ex As Exception

            Monitor.Log(
                "Deluxe Grabber Fix profiler failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    Private Shared Sub DgfUpdatePrefix(ByRef __state As Long)

        __state = Stopwatch.GetTimestamp()

    End Sub

    Private Shared Sub DgfUpdatePostfix(__state As Long)

        If __state <= 0 Then Return

        Dim elapsed As Double =
            (Stopwatch.GetTimestamp() - __state) *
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

    ' ==========================================
    ' DELUXE GRABBER REDUX COMPATIBILITY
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

                Monitor.Log(
                    "DGR entry type not found.",
                    LogLevel.Warn
                )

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
            End If

            ' Skip the original event handler.
            ' The queued location will be processed on UpdateTicked.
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

        Try

            _dgrGrabAtLocation.Invoke(location)

        Catch ex As Exception

            Monitor.Log(
                "DGR queued processing failed: " & ex.Message,
                LogLevel.Warn
            )

        End Try

    End Sub

    ' ==========================================
    ' UPDATE TICK
    ' ==========================================

    Private Sub OnUpdateTicked(
        sender As Object,
        e As UpdateTickedEventArgs
    )

        ' Process at most one queued location per tick.
        ProcessPendingDGRLocation()

        If _reportWatch.ElapsedMilliseconds >=
            REPORT_INTERVAL_MS Then

            ReportPerformance()
            ResetStatistics()

        End If

    End Sub

    ' ==========================================
    ' PERFORMANCE REPORT
    ' ==========================================

    Private Sub ReportPerformance()

        Dim updateAverage As Double = 0
        Dim drawAverage As Double = 0
        Dim frameAverage As Double = 0
        Dim dgfAverage As Double = 0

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
            dgfAverage = _dgfUpdateTotalMs / _dgfUpdateSamples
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
            "========== PERFORMANCE REPORT V4 ==========",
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
                "DGR QUEUE | Pending locations: {0}",
                _pendingLocations.Count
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
            "============================================",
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

        ResetGCStatistics()
        _reportWatch.Restart()

    End Sub

End Class
