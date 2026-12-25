using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Blackjack.Application;

internal sealed class PlanHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal PlanHandle(nint pointer) : base(true) => SetHandle(pointer);
    protected override bool ReleaseHandle() { Native.Release(handle); return true; }
}

internal static unsafe partial class Native
{
    private const string Dll = "blackjack_native";
    internal const int ErrorSize = 512;
    internal const uint Version = 2;
    internal struct Player { public int Counting, Second, Threshold, Playing, Enter, Leave; }
    internal struct Profile { public byte* Count; public ulong CountLength; public byte* Strategy; public ulong StrategyLength; }
    internal struct Policy { public byte* Text; public ulong Length; }
    internal struct PlayerOptions { public int Initial, InsuranceEnabled, InsuranceThreshold; }
    internal struct Options
    {
        public uint Size, Abi, DoubleHard, DoubleSoft, Early;
        public int SurrenderAfterSplit, SurrenderMulti, DealerSequence, Liability, HitSplitAces;
        public PlayerOptions* Players; public ulong PlayerCount;
    }
    internal struct Selection
    {
        public int Id, Flags, Signal, Steps, Rounding, Min, Max, Depth, CountFactor, DepthFactor;
    }
    internal struct Config
    {
        public uint Size, Abi;
        public int Decks, Cut, FixedRounds, Burns, H17, Das, Rsa, Insurance, Hands, Pairs;
        public uint Late, Num, Den, Rng, Shuffle, Template;
        public ulong Cap, Budget;
        public Player* Players;
        public ulong PlayerCount;
        public Seat* Seats;
        public ulong SeatCount;
        public Selection* Coverage;
        public ulong CoverageCount;
    }
    #pragma warning disable CS0649 // Native output fields are written through pointers.
    internal struct Info
    {
        public int Id, Columns;
        public uint Mask, Flags;
        public ulong Slots, Bytes;
    }
    internal struct Request
    {
        public uint Size, Abi;
        public BatchRequest Batch;
        public byte* Faces;
        public ulong Count;
    }
    internal struct Key
    {
        public int Player, Activity, HasCount, Count, Depth, Reserved;
        public readonly Bucket Decode() => new(Activity, HasCount == 1 ? Count : null, Depth);
    }
    internal struct Row { public Key Key; public ulong Rounds, Hands, Splits; }
    internal struct Joint { public Key Key; public long X, Y; public ulong Frequency; }
    internal struct Wide { public ulong Low; public long High; }
    internal struct Buffers
    {
        public uint Size, Abi;
        public Row* Rows; public ulong RowCount;
        public long* Narrow; public ulong NarrowCount;
        public Wide* Wide; public ulong WideCount;
        public Counters* Extras; public ulong ExtraCount;
        public Joint* Joint; public ulong JointCount;
    }
    internal struct Totals
    {
        public ulong Rows, Narrow, Wide, Extras, Joint, Batch, Shoes, Rounds;
        public long Scale;

        public readonly int Bytes => checked((int)(Rows * (ulong)sizeof(Row) + Narrow * 8 +
            Wide * (ulong)sizeof(Native.Wide) + Extras * (ulong)sizeof(Counters) + Joint * (ulong)sizeof(Native.Joint)));

        public readonly Buffers Bind(byte* data)
        {
            var rows = (Row*)data;
            var narrow = (long*)(rows + Rows);
            var wide = (Native.Wide*)(narrow + Narrow);
            var extras = (Counters*)(wide + Wide);
            var joint = (Native.Joint*)(extras + Extras);
            return new() { Size = (uint)sizeof(Buffers), Abi = Version,
                Rows = rows, RowCount = Rows, Narrow = narrow, NarrowCount = Narrow,
                Wide = wide, WideCount = Wide, Extras = extras, ExtraCount = Extras,
                Joint = joint, JointCount = Joint };
        }
    }

    #pragma warning restore CS0649
    [LibraryImport(Dll, EntryPoint = "blackjack_abi_version")]
    internal static partial uint Abi();
    [LibraryImport(Dll, EntryPoint = "bj_compile_v2")]
    internal static partial int Compile(Config* config, nint* plan, Info* info, ulong count, byte* error, ulong length);
    [LibraryImport(Dll, EntryPoint = "bj_compile_profiles_v2")]
    internal static partial int CompileProfiles(Config* config, Profile* profiles, ulong profileCount,
        nint* plan, Info* info, ulong count, byte* error, ulong length);
    [LibraryImport(Dll, EntryPoint = "bj_compile_policies_v2")]
    internal static partial int CompilePolicies(Config* config, Profile* profiles, ulong profileCount,
        Options* options, Policy* policies, ulong policyCount, nint* plan, Info* info, ulong count, byte* error, ulong length);
    [LibraryImport(Dll, EntryPoint = "bj_builtin_chart_v2")]
    internal static partial int BuiltInChart(int decks, int h17, int das, byte* actions, ulong capacity, byte* error, ulong length);
    [LibraryImport(Dll, EntryPoint = "bj_release_v2")]
    internal static partial void Release(nint plan);
    [LibraryImport(Dll, EntryPoint = "bj_run_batch_v2")]
    internal static partial int Run(nint plan, Request* request, Buffers* buffers, Totals* totals, byte* error, ulong length);

    internal static void Check(int status, byte* error)
    {
        if (status != 0) throw new NativeSimulationException(status,
            Marshal.PtrToStringUTF8((nint)error) ?? $"Native status {status}");
    }
}

public unsafe sealed class NativePlan : IDisposable
{
    private readonly PlanHandle handle;
    private readonly Coverage[] coverage;
    private readonly PlanInfo[] info;
    private readonly ulong transferLimit;
    private readonly object sync = new();
    private Native.Totals capacity;
    public IReadOnlyList<PlanInfo> Info => Array.AsReadOnly(info);

    public NativePlan(SimulationConfig config, bool startEmpty = false, ulong transferLimit = 256UL << 20)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (IntPtr.Size != 8 || Native.Abi() != Native.Version || sizeof(Native.Config) != 136 ||
            sizeof(Native.Request) != 64 || sizeof(Native.Info) != 32 || sizeof(Native.Buffers) != 88 ||
            sizeof(Native.Totals) != 72 || sizeof(Native.Row) != 48 || sizeof(Native.Joint) != 48 ||
            sizeof(Native.Wide) != 16 || sizeof(Counters) != 72 || sizeof(Seat) != 8)
            throw new PlatformNotSupportedException("Expected x64 blackjack ABI v2.");
        this.transferLimit = transferLimit;
        coverage = config.Coverage.ToArray();
        var players = config.Players.Select(p => new Native.Player {
            Counting = p.Counting ? 1 : 0, Second = p.SecondAt.HasValue ? 1 : 0,
            Threshold = p.SecondAt ?? 0, Playing = p.InitiallyPlaying ? 1 : 0,
            Enter = p.EnterAt, Leave = p.LeaveAt }).ToArray();
        var seats = config.Seats.ToArray();
        var selected = coverage.Select(c => new Native.Selection {
            Id = c.Player, Flags = (int)c.Flags, Signal = (int)c.Signal, Steps = c.Steps,
            Rounding = (int)c.Rounding, Min = c.Minimum, Max = c.Maximum, Depth = c.DepthWidth,
            CountFactor = c.HistogramCountWidth, DepthFactor = c.HistogramDepthFactor }).ToArray();
        var compiled = new Native.Info[coverage.Length];
        byte* error = stackalloc byte[Native.ErrorSize];
        nint plan = 0;
        fixed (Native.Player* p = players)
        fixed (Seat* s = seats)
        fixed (Native.Selection* c = selected)
        fixed (Native.Info* output = compiled)
        {
            var input = new Native.Config {
                Size = (uint)sizeof(Native.Config), Abi = Native.Version, Decks = config.Decks,
                Cut = config.Cut, FixedRounds = config.FixedRounds, Burns = config.Burns,
                H17 = config.HitSoft17 ? 1 : 0, Das = config.DoubleAfterSplit ? 1 : 0,
                Rsa = config.ResplitAces ? 1 : 0, Insurance = (int)config.Insurance, Hands = config.MaxHands,
                Pairs = config.EqualValuePairs ? 1 : 0, Late = config.LateUpcards, Num = config.NaturalNumerator,
                Den = config.NaturalDenominator, Rng = 1, Shuffle = 1, Template = 1,
                Cap = config.MaxShoes, Budget = config.BudgetBytes, Players = p, PlayerCount = (ulong)players.Length,
                Seats = s, SeatCount = (ulong)seats.Length, Coverage = c, CoverageCount = (ulong)selected.Length };
            bool needsOptions=config.Decks<4 || config.DoubleHard!=null || config.DoubleSoft!=null ||
                config.EarlyUpcards!=0 || config.SurrenderAfterSplit || config.SurrenderMulti || config.HitSplitAces ||
                config.DealerSequence!=DealerSequence.AmericanPeek || config.Liability!=Liability.All ||
                config.Players.Any(player=>player.InitialRunningCount!=0 || player.InsuranceThreshold!=null ||
                    player.CountTags!=null || player.Strategy!=null || player.Participation!=null);
            if(!needsOptions)
                Native.Check(Native.Compile(&input,&plan,output,input.CoverageCount,error,Native.ErrorSize),error);
            else
            {
                var profiles = new Native.Profile[players.Length];
                var policies = new Native.Policy[players.Length];
                var options = config.Players.Select(player => new Native.PlayerOptions {
                    Initial = player.InitialRunningCount, InsuranceEnabled = player.InsuranceThreshold.HasValue ? 1 : 0,
                    InsuranceThreshold = player.InsuranceThreshold ?? 0 }).ToArray();
                try
                {
                    for (var i = 0; i < profiles.Length; i++)
                    {
                        var player = config.Players[i];
                        if (player.CountTags is not null)
                        {
                            profiles[i].Count = (byte*)Marshal.StringToCoTaskMemUTF8(player.CountTags);
                            profiles[i].CountLength = (ulong)System.Text.Encoding.UTF8.GetByteCount(player.CountTags);
                        }
                        if (player.Strategy is not null)
                        {
                            profiles[i].Strategy = (byte*)Marshal.StringToCoTaskMemUTF8(player.Strategy);
                            profiles[i].StrategyLength = (ulong)System.Text.Encoding.UTF8.GetByteCount(player.Strategy);
                        }
                        if (player.Participation is not null)
                        {
                            policies[i].Text = (byte*)Marshal.StringToCoTaskMemUTF8(player.Participation);
                            policies[i].Length = (ulong)System.Text.Encoding.UTF8.GetByteCount(player.Participation);
                        }
                    }
                    fixed (Native.Profile* profile = profiles)
                    fixed (Native.PlayerOptions* playerOptions = options)
                    fixed (Native.Policy* policy = policies)
                    {
                        var extended = new Native.Options { Size = (uint)sizeof(Native.Options), Abi = Native.Version,
                            DoubleHard = config.DoubleHard ?? 0x1ffffc, DoubleSoft = config.DoubleSoft ?? 0x1ffffc,
                            Early = config.EarlyUpcards, SurrenderAfterSplit = config.SurrenderAfterSplit ? 1 : 0,
                            SurrenderMulti = config.SurrenderMulti ? 1 : 0, DealerSequence = (int)config.DealerSequence,
                            Liability = (int)config.Liability, HitSplitAces = config.HitSplitAces ? 1 : 0,
                            Players = playerOptions, PlayerCount = (ulong)options.Length };
                        Native.Check(Native.CompilePolicies(&input, profile, (ulong)profiles.Length, &extended, policy, (ulong)policies.Length,
                            &plan, output, input.CoverageCount, error, Native.ErrorSize), error);
                    }
                }
                finally
                {
                    foreach (var profile in profiles)
                    {
                        Marshal.FreeCoTaskMem((nint)profile.Count);
                        Marshal.FreeCoTaskMem((nint)profile.Strategy);
                    }
                    foreach (var policy in policies) Marshal.FreeCoTaskMem((nint)policy.Text);
                }
            }
        }
        handle = new(plan);
        info = new PlanInfo[compiled.Length];
        for (int i = 0; i < compiled.Length; i++)
        {
            var m = compiled[i];
            if (m.Id != coverage[i].Player || m.Flags != (uint)coverage[i].Flags ||
                m.Columns != ((m.Flags & 1) == 0 ? 5 : 14) || m.Mask >> m.Columns != 0)
                throw new InvalidDataException("Invalid compile metadata.");
            info[i] = new(m.Id, m.Columns, m.Mask, m.Slots, m.Bytes);
            if (startEmpty) continue;
            var rows = Math.Min(256UL, m.Slots);
            capacity.Rows += rows;
            for (int j = 0; j < m.Columns; j++)
                if ((m.Mask & (1u << j)) != 0) capacity.Wide += rows;
                else capacity.Narrow += rows;
            if ((m.Flags & 6) != 0) capacity.Extras += rows;
            if ((m.Flags & 8) != 0) capacity.Joint += rows;
        }
        if ((ulong)capacity.Bytes > transferLimit) capacity = default;
    }

    public void Dispose() => handle.Dispose();
    public BatchResult Run(BatchRequest request) => Execute(request, null);
    public BatchResult Scripted(BatchRequest request, ReadOnlySpan<byte> faces)
    {
        if (faces.IsEmpty) throw new ArgumentException("A scripted prefix is required.", nameof(faces));
        return Execute(request, faces.ToArray());
    }

    private BatchResult Execute(BatchRequest request, byte[]? faces)
    {
        bool held = false;
        try
        {
            // Hold the same plan across sizing, deterministic replay and conversion.
            handle.DangerousAddRef(ref held);
            Native.Totals size;
            lock (sync) size = capacity;
            byte* error = stackalloc byte[Native.ErrorSize];
            fixed (byte* script = faces)
            {
                var batch = new Native.Request { Size = (uint)sizeof(Native.Request), Abi = Native.Version,
                    Batch = request, Faces = script, Count = (ulong)(faces?.Length ?? 0) };
                for (int retry = 0; ; retry++)
                {
                    int bytes = size.Bytes;
                    if ((ulong)bytes > transferLimit) throw new InvalidOperationException("Transfer budget exceeded.");
                    var lease = ArrayPool<byte>.Shared.Rent(Math.Max(bytes, 1));
                    try
                    {
                        fixed (byte* data = lease)
                        {
                            var buffers = size.Bind(data);
                            Native.Totals totals = default;
                            int status = Native.Run(handle.DangerousGetHandle(), &batch, &buffers,
                                &totals, error, Native.ErrorSize);
                            if (status == 1 && retry == 0) { size = totals; continue; }
                            Native.Check(status, error);
                            if (retry != 0) lock (sync) capacity = size;
                            return Decode(request, totals, buffers, faces != null, retry);
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(lease); }
                }
            }
        }
        finally { if (held) handle.DangerousRelease(); }
    }

    private BatchResult Decode(BatchRequest request, Native.Totals t, Native.Buffers b, bool script, int retries)
    {
        if (t.Batch != request.Batch || t.Shoes != request.Shoes || t.Rounds == 0 || t.Scale <= 0 ||
            t.Rows > b.RowCount || t.Narrow > b.NarrowCount || t.Wide > b.WideCount ||
            t.Extras > b.ExtraCount || t.Joint > b.JointCount)
            throw new InvalidDataException("Invalid native batch totals.");
        ulong row = 0, narrow = 0, wide = 0, extra = 0, joint = 0;
        var players = new PlayerResult[info.Length];
        for (int i = 0; i < info.Length; i++)
        {
            var meta = info[i];
            ulong start = row;
            while (row < t.Rows && b.Rows[row].Key.Player == meta.Player) row++;
            ulong length = row - start;
            if (length == 0 || length > meta.Slots) throw new InvalidDataException("Invalid player span.");
            var rows = new ResultRow[checked((int)length)];
            ulong rounds = 0, played = 0;
            for (ulong r = 0; r < length; r++)
            {
                var v = b.Rows[start + r];
                if (v.Key.Activity is < 0 or > 4 || v.Key.HasCount is < 0 or > 1 || v.Rounds == 0)
                    throw new InvalidDataException("Invalid activity row.");
                if (v.Key.Activity != 4) rounds = checked(rounds + v.Rounds);
                if (v.Key.Activity is 1 or 2) played = checked(played + v.Rounds);
                Counters? counters = null;
                if ((coverage[i].Flags & (CollectionFlags.Signs | CollectionFlags.Actions)) != 0)
                {
                    if (extra >= t.Extras) throw new InvalidDataException("Missing counters.");
                    counters = b.Extras[extra++];
                }
                rows[r] = new(v.Key.Decode(), v.Rounds, v.Hands, v.Splits, new Int128[meta.Columns], counters);
            }
            if (rounds != t.Rounds) throw new InvalidDataException("Dealer rounds do not reconcile.");
            for (int j = 0; j < meta.Columns; j++)
            {
                bool isWide = (meta.WideMask & (1u << j)) != 0;
                if (length > (isWide ? t.Wide - wide : t.Narrow - narrow))
                    throw new InvalidDataException("Missing moment values.");
                foreach (var item in rows)
                {
                    if (isWide)
                    {
                        var value = b.Wide[wide++];
                        item.Moments[j] = ((Int128)value.High << 64) | value.Low;
                    }
                    else item.Moments[j] = b.Narrow[narrow++];
                }
            }
            var histogram = new List<JointReturn>();
            ulong frequency = 0;
            while (joint < t.Joint && b.Joint[joint].Key.Player == meta.Player)
            {
                var h = b.Joint[joint++];
                histogram.Add(new(h.Key.Decode(), h.X, h.Y, h.Frequency));
                frequency = checked(frequency + h.Frequency);
            }
            if (frequency != (coverage[i].Flags.HasFlag(CollectionFlags.Distribution) ? played : 0))
                throw new InvalidDataException("Histogram does not reconcile.");
            players[i] = new(coverage[i], meta.WideMask, rows, histogram.ToArray());
        }
        if (row != t.Rows || narrow != t.Narrow || wide != t.Wide || extra != t.Extras || joint != t.Joint)
            throw new InvalidDataException("Unexpected batch payload.");
        return new(request, t.Rounds, t.Scale, players, script, retries);
    }
}
