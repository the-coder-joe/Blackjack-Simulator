# Desktop performance prototype

From the repository root, with the .NET 10 SDK installed, run

```powershell
dotnet run --project src/Blackjack.Desktop -c Release -- --prototype
```

1. Edit the +3 wager from $50 to $75. Watch the summary, row and both charts change. Enter moves down, Escape restores a pending invalid edit, and Reset bets restores the entire ramp. Wagers accept positive whole dollars through $9,999.
2. Run **Resize test** with the window restored at its default size. The window cycles through different widths and heights for ten seconds. Record the held readings. The charts use spare width while the table keeps its width where possible.
3. Select a worker count, press **Start load**, and repeat the test at the same size. Each worker repeatedly generates batches of random numbers on a below-normal priority thread. The rate is millions of synthetic draws per second. Stop load releases the workers.
4. Press **Reset metrics** to resume live sampling. Try dragging the window edges, dragging both dividers, scrolling and editing under load. Test manual resizing separately because the operating system may handle interactive drags differently. Compare the same device, display, scaling and window sizes.

## Repeatable check

```powershell
dotnet build src/Blackjack.Desktop -c Release
dotnet src/Blackjack.Desktop/bin/Release/net10.0/Blackjack.Desktop.dll --verify-prototype
```

The second command opens a real window. Leave it visible and uninterrupted. It checks editing, invalidation and reset, saves a preview in the build directory, samples 24 alternating wager edits per condition and performs idle and loaded resize sweeps. It prints timings and closes automatically. It checks functional behavior, including that resizing did not apply new analysis results. Timing targets are evaluated separately.

## Reading the measurements

- **UI gaps** are stopwatch intervals between Avalonia animation callbacks. The live probe continually requests callbacks, so idle CPU usage includes instrumentation. These gaps can expose UI stalls. Measuring actual display presentation requires a separate platform trace.
- Percentiles cover the latest 4,096 intervals. Max, gaps over 33 ms, managed allocations across the process and generation 0 collections accumulate since reset or sweep start. Held test readings stay visible until the next test or reset.
- **Last edit** spans validation, the asynchronous synthetic analysis and assigning the UI values. It excludes waiting for keyboard dispatch and rendering to screen. The verifier changes the actual text field programmatically.
- The synthetic analysis uses 41 count bins and 100 independent rounds per hour. Its invented frequencies, edges and volatility exercise the display. No real cards are simulated. The UI calls IPrototypeAnalysis so this fixture is independent of the native engine.

