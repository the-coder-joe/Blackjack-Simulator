# Blackjack Simulator

A Windows app that simulates blackjack games and shows what a set of rules, players and bets is worth.

## Install

1. Download [BlackjackSimulator-Setup.exe](https://github.com/the-coder-joe/Blackjack-Simulator/releases/latest/download/BlackjackSimulator-Setup.exe).
2. Open it. If Windows shows "Windows protected your PC", choose **More info**, then **Run anyway**. This appears because the installer is not signed.
3. Start **Blackjack Simulator** from the Start menu.

It needs 64-bit Windows 10 or 11. Nothing else has to be installed, and it does not ask for an administrator password.

To update, download and run the newest installer. Your setups and results are kept. They are stored in `%LOCALAPPDATA%\BlackjackSimulator` and stay there if you uninstall.

## First simulation

Open **Game setup**, choose the table rules, click a seat to add a player, and run the simulation. The outcome opens in **Results**, where you can change bets without running it again.

## Build from source

Use Windows x64, Visual Studio 2022 with C++ tools, CMake and the .NET 10 SDK. Build the native DLL first so the desktop project can copy it into its output directory.

```powershell
cmake -S . -B build/native -G "Visual Studio 17 2022" -A x64
cmake --build build/native --config Release
dotnet build BlackjackSimulator.slnx -c Release -m:1
dotnet src/Blackjack.Desktop/bin/Release/net10.0/Blackjack.Desktop.dll
```

To build the installer, see [packaging](packaging/README.md).

## Documents

[Results](Results-Plan.md), [Game setup](completed/Game-Setup-Plan.md), [UI notes](UI-Plan.md) and [simulator requirements](Blackjack-Requirements.md).

## Scope

X and Y are dollar wagers. The outer count cells include the tails. Large chip searches produce bounded candidates without a global optimality guarantee. [Storage](Storage.md#working-memory-and-disk) spills large runs to disk and supports offline streaming repricing. Desktop views that load a complete result still require a selection of at most 256 MiB decoded. See the [requirements audit](Parity-Audit.md) for the remaining gaps, including historical datasets, bonus rules and external verification.

Risk calculations assume fixed wagers by count and independent stationary opportunity returns. The diffusion approximation omits overshoot and minimum playable stakes. Comparisons without sufficient lineage, including related cuts without a recorded shared horizon, leave paired uncertainty unavailable.

See the [remaining UI work](UI-Checklist.md), [verification steps](Validation.md) and [completed plans](completed/).
