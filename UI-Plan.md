# Desktop UI

[Results](Results-Plan.md) and [Game setup](Game-Setup-Plan.md) are the planned pages. Game setup has a [mockup](mockups/game-setup.html) that is not fully approved yet. Its [look is chosen](Game-Setup-Plan.md#approved-look). Other page layouts and workflows have not been approved.

## Responsiveness and live resizing

Treat interaction latency as a release criterion. Test the summary, editable grid and a chart under continuous resizing before choosing controls. These are proposed budgets for a warmed-up Release build on recorded hardware. They have yet to be measured.

| Interaction | Proposed target | Measurement |
|---|---|---|
| Type a wager, move focus, select a row | p95 ≤ 3 ms, p99 ≤ 5 ms | From UI event dispatch through updating local state and requesting a redraw. Record presentation separately. |
| See the changed value or selection | Aim for the next frame. p95 within two refresh intervals | From input to the first presented frame showing the change |
| Drag a window edge, scroll or resize a pane continuously | Aim for one update per refresh. At least 99% of frame gaps within 1.5 refresh intervals. Flag every gap over 33 ms. | Consecutive presented frames while the visible content is changing |
| Reprice a single wager with aggregates already in memory | p95 ≤ 50 ms | From commit to the first presented frame with the new summary and visible rows |

One refresh interval is 16.67 ms at 60 Hz, 8.33 ms at 120 Hz and 6.94 ms at 144 Hz. A fast event handler alone cannot establish what the user saw. Report the slowest frame alongside percentiles so a single long freeze stays visible.

### Keep interaction independent of computation

- Update the editor immediately. Run analysis, archive access and native calls away from the UI thread. An asynchronous method can still run expensive work before its first await. Test for that explicitly.
- Keep the latest pending edit and discard superseded responses. Apply a consistent result in one UI update, changing only affected values. Preserve existing row objects, focus and selection. Avoid rebuilding the visual tree or allocating a fresh grid on every edit.
- Limit progress display updates to about ten per second and replace queued progress with the newest sample. Deliver completion and failures promptly. Test worker counts under load and choose a default that preserves input and frame budgets. Report the throughput tradeoff.
- Use [compiled bindings](https://docs.avaloniaui.net/docs/data-binding/compiled-bindings) and [virtualization for long lists](https://docs.avaloniaui.net/docs/app-development/performance). Keep scrolling regions bounded so off-screen rows can be skipped. Stop refreshing hidden charts.

### Live resize behavior

- Follow the drag continuously. Resize must cause zero analysis requests, archive reads or simulation restarts. Reuse the current data and chart series. Coalesce expensive drawing work to the latest size once per frame.
- Use predictable column widths and let the remaining space flex. Avoid measuring every row to find a width during a drag. Keep the same controls mounted and change compact mode only when crossing a width threshold. Use slightly different collapse and expand thresholds to prevent flicker at the boundary.
- Keep chart axes and plots visible during the drag. If profiling shows that label placement or point reduction is expensive, reuse cached geometry during motion and refine it when the drag ends. Never delay the whole window layout until the drag ends.

### Performance test before building out the UI

1. Build the smallest realistic Avalonia fixture with the summary, editable rows, a populated chart and simulated progress. Use representative and worst-case datasets. Run without a debugger.
2. Drag edges and corners for 30 seconds, repeatedly crossing the compact threshold. Maximize, restore, scroll, type rapidly and move between monitors with different scaling where available. Check for blank frames, jumps, lost focus and stale values.
3. Repeat idle and under sustained simulation load on Windows, Linux and macOS. Use a CPU load fixture until the engine is ready, then repeat with real jobs. Include a high-refresh display where available.
4. Record hardware, OS, rendering backend, scaling, refresh rate, dataset and worker count. Collect event timestamps and presentation traces. Label render callbacks as proxies if presentation timing is unavailable. Correlate long frames with layout, chart rendering, garbage collection and CPU saturation. Retest the same workload after fixes.

