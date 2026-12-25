using Blackjack.Application;

internal static class WorkspaceChecks
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), $"blackjack-workspace-{Guid.NewGuid():N}");
        try
        {
            var repository = new RunRepository(Path.Combine(root, "runs"));
            var store = new WorkspaceStore(Path.Combine(root, "workspaces"));
            var a = await repository.PublishAsync(Fixture(78, 2, 51));
            var b = await repository.PublishAsync(Fixture(78, 5, 52));
            var c = await repository.PublishAsync(Fixture(77, 3, 53));
            var player = a.Run.Players.Single().PlayerId;
            var laterWagers = Ramp(100);
            var edit = Ramp(50) with { Depth = [new(80, laterWagers.X, laterWagers.Y)] };
            var first = new ComparePin("$50, \"first\"", a.Run.RunId, player, edit);
            edit.X[23] = 75;
            var second = new ComparePin("$75", a.Run.RunId, player, edit, 150);
            var pins = new[] { first, second };
            var flags = new bool[41];
            flags[23] = true;
            var baseline = store.Save(new()
            {
                Name = "Baseline", Ramp = edit, Locked = flags, Pins = pins,
                SelectedRunId = a.Run.RunId, SelectedPlayerId = player, Workers = 3, BatchSize = 2, Seed = 64
            });
            pins[0] = second;
            edit.X[23] = 99;
            laterWagers.X[23] = 200;
            flags[23] = false;
            baseline.Ramp.X[23] = 88;
            baseline.Pins[0].Ramp.X[23] = 88;
            Check(baseline.Ramp.X[23] == 75 && baseline.Locked[23] && baseline.Pins[0].Ramp.X[23] == 50,
                "Snapshot kept mutable aliases.");

            var copy = store.SaveAs(baseline with { Ramp = Ramp(125) }, "Spread study");
            Check(copy.Id != baseline.Id && store.List().Count == 2 && store.Open(copy.Id).Ramp.X[23] == 125,
                "Save As did not create an independent workspace.");
            try { store.Save(baseline with { Bankroll = double.NaN }); }
            catch (ArgumentException) { }
            var reopened = store.Open(baseline.Id);
            Check(reopened.Ramp.X[23] == 75 && reopened.Locked[23] && reopened.Pins[0].Ramp.X[23] == 50 &&
                reopened.Pins[1].Ramp.X[23] == 75 && reopened.SelectedRunId == a.Run.RunId &&
                reopened.SelectedPlayerId == player && reopened.Workers == 3 && reopened.BatchSize == 2 &&
                reopened.Seed == 64 && reopened.Bankroll == baseline.Bankroll &&
                reopened.Pins[0].Ramp.Depth.Single().X[23] == 100,
                "Reopening changed baseline settings or pins.");

            var catalog = await repository.FindAsync();
            Check(WorkspaceAnalysis.Match(new(), catalog)?.Summary.Run.RunId == b.Run.RunId &&
                WorkspaceAnalysis.Match(new(), catalog.Reverse(), a.Run.RunId, player)?.Summary.Run.RunId == a.Run.RunId &&
                WorkspaceAnalysis.Match(new() { Cut = 77 }, catalog, a.Run.RunId, player)?.Summary.Run.RunId == c.Run.RunId &&
                WorkspaceAnalysis.Match(new() { Cut = 76 }, catalog) == null,
                "Sample selection did not honor the selected run, game or completed size.");
            Check(WorkspaceAnalysis.Match(new() { Players = [new(SecondAt: 3)], Seats = [new(0, 1), new(0, 2)] },
                    catalog) == null &&
                WorkspaceAnalysis.Match(new() { Coverage = [new(Flags: CollectionFlags.Distribution)] }, catalog) == null &&
                WorkspaceAnalysis.Match(new() { NaturalNumerator = 6, NaturalDenominator = 4, MaxShoes = 200 },
                    catalog)?.Summary.Run.RunId == b.Run.RunId,
                "Sample matching failed to distinguish gameplay, coverage and execution settings.");
            var tied = catalog.Where(entry => entry.Summary.Run.Config.Cut == 78).Select(entry => entry with
            {
                Summary = entry.Summary with { Run = entry.Summary.Run with { DealerRounds = 7,
                    CompletedAt = DateTimeOffset.UnixEpoch } }
            }).ToArray();
            var expectedTie = tied.MinBy(entry => entry.Summary.Run.RunId.ToString("D"), StringComparer.Ordinal);
            Check(WorkspaceAnalysis.Match(new(), tied) == expectedTie &&
                WorkspaceAnalysis.Match(new(), tied.Reverse()) == expectedTie, "Run tie-breaking depends on catalog order.");

            var csv = Path.Combine(root, "comparison.csv");
            await WorkspaceAnalysis.ExportCsvAsync(repository, reopened.Pins, csv);
            var export = File.ReadAllText(csv);
            Check(export.Contains("Hourly SE,Edge SE") && export.Contains("Comparative score SE"),
                "Missing uncertainty columns.");
            var reportPath = Path.Combine(root, "analysis.html");
            await AnalysisReport.ExportAsync(repository, reopened.Pins, reportPath);
            var report = File.ReadAllText(reportPath);
            Check(report.Contains("Edge SE") && report.Contains("SD per original hand"), "Missing report metrics.");
            Check(export.Contains("\"$50, \"\"first\"\"\"") &&
                export.Split(a.Run.RunId.ToString("D")).Length == 3 && !export.Contains(b.Run.RunId.ToString("D")) &&
                export.Contains(",True,TargetReached,") && export.Contains(",112.5,"),
                "Export lost exact pins, sample provenance, CSV quoting or repriced results.");

            var location = catalog.Single(entry => entry.Summary.Run.RunId == a.Run.RunId).ArchivePath;
            var backup = Path.Combine(root, "backup.bjarchive");
            File.Move(location, backup);
            var missing = await WorkspaceAnalysis.PricePinAsync(repository, reopened.Pins[0]);
            var other = await WorkspaceAnalysis.PricePinAsync(repository, new("B", b.Run.RunId,
                b.Run.Players[0].PlayerId, Ramp(50)));
            Check(missing.Price == null && missing.Error?.Contains(a.Run.RunId.ToString("D")) == true &&
                other.Price?.Profit == 75, "Missing pins were substituted or prevented pricing an available row.");
            await WorkspaceAnalysis.ExportCsvAsync(repository, [missing.Pin, other.Pin], csv);
            export = File.ReadAllText(csv);
            Check(export.Contains("Could not price player") && export.Contains(b.Run.RunId.ToString("D")) &&
                export.Contains(",75,"), "The export dropped a missing row or its available neighbor.");
            var oldMethod = await WorkspaceAnalysis.PricePinAsync(repository, other.Pin with { AnalysisVersion = 15 });
            Check(oldMethod.Price == null && oldMethod.Error?.Contains("15") == true,
                "A pin was repriced using a different method version.");
            await repository.ImportAsync(backup);
            var restored = await WorkspaceAnalysis.PricePinAsync(repository, reopened.Pins[0]);
            Check(restored.Error == null && restored.Price?.Profit == 75,
                "Reimport did not restore the pinned result.");
            var updated = store.Save(copy with { Name = "Updated study", Ramp = Ramp(150) });
            Check(updated.Id == copy.Id && store.Open(copy.Id).Ramp.X[23] == 150 &&
                store.List().Count == 2 && store.Open(baseline.Id).Name == "Baseline",
                "Saving an open study did not update its existing snapshot.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static BetRamp Ramp(decimal countThree)
    {
        var x = Enumerable.Repeat(10m, 41).ToArray();
        x[23] = countThree;
        return new(x, x.ToArray());
    }

    private static SavedRun Fixture(int cut, ulong rounds, ulong seed)
    {
        var config = new SimulationConfig { Cut = cut };
        var scenario = new SimulationScenario("workspace", config, seed, 0, new(SimulationTargetKind.Shoes, 1));
        var options = new SimulationRunOptions(1, 1);
        var completed = new SimulationRunResult(scenario.Id, SimulationStatus.Completed, scenario.Target, 1, rounds, 1,
            new(options, 1, 1, false), null);
        ResultRow[] rows = [new(new(1, 3, 39), 1, 1, 0, [3, 0, 9, 0, 0], null),
            new(new(1, 0, 0), rounds - 1, rounds - 1, 0, [0, 0, 0, 0, 0], null)];
        var batch = new BatchResult(new(seed, 0, 0, 0, 1), rounds, 2,
            [new(config.Coverage[0], 0, rows, [])]);
        return SavedRun.FromCompleted(scenario, completed, [batch], Guid.NewGuid());
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
