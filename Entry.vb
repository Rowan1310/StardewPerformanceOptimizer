
Imports System
Imports System.Diagnostics
Imports HarmonyLib
Imports Microsoft.Xna.Framework
Imports StardewModdingAPI
Imports StardewModdingAPI.Events
Imports StardewValley

Public Class Entry
    Inherits [Mod]

    Private Const REPORT_INTERVAL_MS As Long = 30000

    Private _harmony As Harmony
    Private _reportWatch As Stopwatch

    Private _gc0Start As Integer
    Private _gc1Start As Integer
    Private _gc2Start As Integer

    Private Shared _updateSamples As Long
    Private Shared _drawSamples As Long

    Private Shared _updateTotalMs As Double
    Private Shared _drawTotalMs As Double

    Private Shared _updateMaxMs As Double
    Private Shared _drawMaxMs As Double

    Private Shared _updateOver16 As Long
    Private Shared _updateOver33 As Long
    Private Shared _updateOver50 As Long
    Private Shared _updateOver100 As Long

    Private Shared _drawOver16 As Long
    Private Shared _drawOver33 As Long
    Private Shared _drawOver50 As Long
    Private Shared _drawOver100 As Long

    Public Overrides Sub Entry(helper As IModHelper)

        _harmony = New Harmony(
            "Custom.StardewPerformanceOptimizer"
        )

        _reportWatch = Stopwatch.StartNew()

        ResetGCStatistics()

        InstallProfilerPatches()

        AddHandler helper.Events.GameLoop.UpdateTicked,
            AddressOf OnUpdateTicked

        Monitor.Log(
            "Stardew Performance Optimizer 3.0.0 initialized.",
            LogLevel.Info
        )

    End Sub

    Private Sub InstallProfilerPatches()

        Try
            Dim updateMethod As Reflection.MethodBase =
                AccessTools.Method(
                    GetType(Game1),
                    "Update",
                    New Type() {GetType(GameTime)}
                )

            If updateMethod IsNot Nothing Then

                _harmony.Patch(
                    updateMethod,
                    New HarmonyMethod(
                        GetType(Entry),
                        NameOf(UpdatePrefix)
                    ),
                    New HarmonyMethod(
                        GetType(Entry),
                        NameOf(UpdatePostfix)
                    )
                )

                Monitor.Log(
                    "Update profiler installed.",
                    LogLevel.Info
                )

            Else
                Monitor.Log(
                    "Game1.Update not found.",
                    LogLevel.Warn
                )
            End If

        Catch ex As Exception
            Monitor.Log(
                "Update profiler error: " & ex.Message,
                LogLevel.Warn
            )
        End Try

        Try
            Dim drawMethod As Reflection.MethodBase =
                AccessTools.Method(
                    GetType(Game1),
                    "Draw",
                    New Type() {GetType(GameTime)}
                )

            If drawMethod IsNot Nothing Then

                _harmony.Patch(
                    drawMethod,
                    New HarmonyMethod(
                        GetType(Entry),
                        NameOf(DrawPrefix)
                    ),
                    New HarmonyMethod(
                        GetType(Entry),
                        NameOf(DrawPostfix)
                    )
                )

                Monitor.Log(
                    "Draw profiler installed.",
                    LogLevel.Info
                )

            Else
                Monitor.Log(
                    "Game1.Draw not found.",
                    LogLevel.Warn
                )
            End If

        Catch ex As Exception
            Monitor.Log(
                "Draw profiler error: " & ex.Message,
                LogLevel.Warn
            )
        End Try

    End Sub

    ' ==========================================
    ' UPDATE PROFILER
    ' ==========================================

    Private Shared Sub UpdatePrefix(
        ByRef __state As Long
    )
        __state = Stopwatch.GetTimestamp()
    End Sub

    Private Shared Sub UpdatePostfix(
        __state As Long
    )

        Dim elapsedMs As Double =
            (Stopwatch.GetTimestamp() - __state) *
            1000.0 / Stopwatch.Frequency

        RecordUpdate(elapsedMs)

    End Sub

    Private Shared Sub RecordUpdate(elapsedMs As Double)

        If elapsedMs <= 0 Then Return

        _updateSamples += 1
        _updateTotalMs += elapsedMs

        If elapsedMs > _updateMaxMs Then
            _updateMaxMs = elapsedMs
        End If

        If elapsedMs >= 16.67 Then
            _updateOver16 += 1
        End If

        If elapsedMs >= 33.33 Then
            _updateOver33 += 1
        End If

        If elapsedMs >= 50 Then
            _updateOver50 += 1
        End If

        If elapsedMs >= 100 Then
            _updateOver100 += 1
        End If

    End Sub

    ' ==========================================
    ' DRAW PROFILER
    ' ==========================================

    Private Shared Sub DrawPrefix(
        ByRef __state As Long
    )
        __state = Stopwatch.GetTimestamp()
    End Sub

    Private Shared Sub DrawPostfix(
        __state As Long
    )

        Dim elapsedMs As Double =
            (Stopwatch.GetTimestamp() - __state) *
            1000.0 / Stopwatch.Frequency

        RecordDraw(elapsedMs)

    End Sub

    Private Shared Sub RecordDraw(elapsedMs As Double)

        If elapsedMs <= 0 Then Return

        _drawSamples += 1
        _drawTotalMs += elapsedMs

        If elapsedMs > _drawMaxMs Then
            _drawMaxMs = elapsedMs
        End If

        If elapsedMs >= 16.67 Then
            _drawOver16 += 1
        End If

        If elapsedMs >= 33.33 Then
            _drawOver33 += 1
        End If

        If elapsedMs >= 50 Then
            _drawOver50 += 1
        End If

        If elapsedMs >= 100 Then
            _drawOver100 += 1
        End If

    End Sub

    ' ==========================================
    ' UPDATE TICK / REPORT INTERVAL
    ' ==========================================

    Private Sub OnUpdateTicked(
        sender As Object,
        e As UpdateTickedEventArgs
    )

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

        If _updateSamples > 0 Then
            updateAverage =
                _updateTotalMs / _updateSamples
        End If

        If _drawSamples > 0 Then
            drawAverage =
                _drawTotalMs / _drawSamples
        End If

        Dim memoryMB As Double =
            GC.GetTotalMemory(False) /
            1024.0 / 1024.0

        Dim gc0 As Integer =
            GC.CollectionCount(0) - _gc0Start

        Dim gc1 As Integer =
            GC.CollectionCount(1) - _gc1Start

        Dim gc2 As Integer =
            GC.CollectionCount(2) - _gc2Start

        Monitor.Log(
            "========== PERFORMANCE REPORT ==========",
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
                "UPDATE SPIKES | >=16ms: {0} | >=33ms: {1} | >=50ms: {2} | >=100ms: {3}",
                _updateOver16,
                _updateOver33,
                _updateOver50,
                _updateOver100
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
                "DRAW SPIKES | >=16ms: {0} | >=33ms: {1} | >=50ms: {2} | >=100ms: {3}",
                _drawOver16,
                _drawOver33,
                _drawOver50,
                _drawOver100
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
            "=========================================",
            LogLevel.Info
        )

    End Sub

    ' ==========================================
    ' RESET STATISTICS
    ' ==========================================

    Private Sub ResetGCStatistics()

        _gc0Start = GC.CollectionCount(0)
        _gc1Start = GC.CollectionCount(1)
        _gc2Start = GC.CollectionCount(2)

    End Sub

    Private Sub ResetStatistics()

        _updateSamples = 0
        _drawSamples = 0

        _updateTotalMs = 0
        _drawTotalMs = 0

        _updateMaxMs = 0
        _drawMaxMs = 0

        _updateOver16 = 0
        _updateOver33 = 0
        _updateOver50 = 0
        _updateOver100 = 0

        _drawOver16 = 0
        _drawOver33 = 0
        _drawOver50 = 0
        _drawOver100 = 0

        ResetGCStatistics()

        _reportWatch.Restart()

    End Sub

End Class
