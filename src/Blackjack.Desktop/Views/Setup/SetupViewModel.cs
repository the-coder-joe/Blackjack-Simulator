using System.Collections.Immutable;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

[Flags]
public enum SetupChange { None = 0, Setup = 1, Issues = 2, Match = 4, Run = 8, Storage = 16, All = 31 }

/// <summary>Inputs the user types. Invalid text stays visible, adds an error and leaves the setup unchanged.</summary>
public enum SetupInput { Cut, FixedRounds, Burns, PayoutNumerator, PayoutDenominator, MaxHands, Amount, Seed, Workers }

public enum SetupRunPhase { Idle, Running, Stopping, Saved, Discarded, Failed }

/// <summary>PlayerIndex is the analyzed player's position in the run's config, not its archive ID.</summary>
public sealed record SetupRunState(SetupRunPhase Phase, SimulationProgress? Progress = null, Guid? RunId = null,
    int PlayerIndex = 0, string? Error = null);

public sealed record SetupMatch(Guid RunId, int PlayerIndex, ulong DealerRounds);

/// <summary>A problem to list. Input is set when typed text is the cause.</summary>
public sealed record SetupProblem(SetupIssue Issue, SetupInput? Input = null);

/// <summary>
/// Everything Game setup shows, with no Avalonia types. Used on one thread: every member is called there and
/// Changed is raised there, after the state is updated.
/// </summary>
public sealed class SetupViewModel : IAsyncDisposable
{
    /// <summary>Loads the saved setup and library from dataFolder. Never throws for an unreadable file.</summary>
    public SetupViewModel(RunRepository repository, string dataFolder) => throw new NotImplementedException();

    public event Action<SetupChange>? Changed;

    public GameSetup Setup => throw new NotImplementedException();
    public SetupLibrary Library => throw new NotImplementedException();
    /// <summary>Errors first, then warnings, then notes. Includes invalid typed text.</summary>
    public ImmutableList<SetupProblem> Problems => throw new NotImplementedException();
    public bool CanRun => throw new NotImplementedException();

    /// <summary>Applies a change to the setup, resolves again and schedules a save.</summary>
    public void Update(Func<GameSetup, GameSetup> change) => throw new NotImplementedException();

    /// <summary>The text to show: what was typed if it is invalid, otherwise the current value.</summary>
    public string Text(SetupInput input) => throw new NotImplementedException();
    /// <summary>Null when the text is valid.</summary>
    public string? InputError(SetupInput input) => throw new NotImplementedException();
    public void SetText(SetupInput input, string text) => throw new NotImplementedException();

    // Run settings outside GameSetup. They are saved with it.
    public bool LowPriority { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    /// <summary>What Workers means when its box is empty.</summary>
    public int AutomaticWorkers => throw new NotImplementedException();

    public SetupMatch? Match => throw new NotImplementedException();
    public SetupRunState Run => throw new NotImplementedException();
    public void StartRun() => throw new NotImplementedException();
    public void StopAndSave() => throw new NotImplementedException();
    public void CancelAndDiscard() => throw new NotImplementedException();
    /// <summary>Completes when no run is active and its last update has been applied.</summary>
    public Task RunFinished => throw new NotImplementedException();

    /// <summary>A file that could not be read or written, for display. Null when storage is fine.</summary>
    public string? StorageProblem => throw new NotImplementedException();
    /// <summary>Writes pending changes now.</summary>
    public Task SaveNowAsync() => throw new NotImplementedException();
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}
