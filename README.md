# Blackjack Simulator

Game setup is [designed](Game-Setup-Plan.md) and has a [build plan](Game-Setup-Build-Plan.md), but its page is not built. Its navigation opens an empty page.

**Outlook** is the planned view of a saved result. See the [Outlook plan](Outlook-Plan.md).

For UI scope see [UI notes](UI-Plan.md); simulator requirements are separate in [Blackjack requirements](Blackjack-Requirements.md).

The simulator runs locally and saves batches and their statistical summaries, so changing a wager can reuse the same deals. A change that affects the cards dealt, such as opening a second spot, requires a compatible saved sample or an explicit new run.

Previously packaged builds predate the current UI cleanup. Rebuild and verify the current source before using a package as evidence of current behavior.

## Build and launch

Use Windows x64, Visual Studio 2022 with C++ tools, CMake and the .NET 10 SDK. Build the native DLL first so the desktop project can copy it into its output directory.

```powershell
cmake -S . -B build/native -G "Visual Studio 17 2022" -A x64
cmake --build build/native --config Release
dotnet build BlackjackSimulator.slnx -c Release -m:1
dotnet src/Blackjack.Desktop/bin/Release/net10.0/Blackjack.Desktop.dll
```

## Outlook

[Outlook](Outlook-Plan.md) is the planned page for examining saved results. Outlook currently has no save or workspace UI. UI features and controls outside Outlook should not be treated as approved designs.

## Scope

X and Y are dollar wagers. The outer count cells include the tails. Large chip searches produce bounded candidates without a global optimality guarantee. [Storage](Storage.md#working-memory-and-disk) spills large runs to disk and supports offline streaming repricing. Desktop views that load a complete result still require a selection of at most 256 MiB decoded. See the [requirements audit](Parity-Audit.md) for the remaining gaps, including historical datasets, bonus rules and external verification.

Risk calculations assume fixed wagers by count and independent stationary opportunity returns. The diffusion approximation omits overshoot and minimum playable stakes. Comparisons without sufficient lineage, including related cuts without a recorded shared horizon, leave paired uncertainty unavailable.

See the [implementation plan](Implementation-Plan.md) and [verification steps](Validation.md).
