
# Stardew Performance Optimizer 3.0.0

Advanced diagnostic profiler for Stardew Valley Android 1.6.x.

## Features

- Game update execution profiling.
- Game rendering execution profiling.
- Update and draw spike detection.
- Maximum and average execution time.
- Managed memory monitoring.
- Garbage collection statistics.
- Automatic performance reports every 30 seconds.

## Spike thresholds

- 16.67 ms
- 33.33 ms
- 50 ms
- 100 ms

## Requirements

- Stardew Valley Android 1.6.x
- SMAPI Android 4.x
- .NET 6.0

## Important

This version is a diagnostic profiler, not an FPS booster.

Game1.Update and Game1.Draw execution times are not equivalent to actual GPU frame times or displayed FPS.

Managed memory is not total Android RAM usage.

Further optimization requires profiling results from real gameplay.
