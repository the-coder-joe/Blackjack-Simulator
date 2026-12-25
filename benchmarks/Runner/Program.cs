using Blackjack.Application;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

if (args.Length != 2 || !ulong.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var target) || target == 0 ||
    !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var workers) || workers <= 0)
{
    Console.Error.WriteLine("Usage: Runner <minimum-dealer-rounds> <workers>");
    return 1;
}
const ulong seed = 20261223, shoesPerBatch = 64;
var config = new SimulationConfig { Insurance = Insurance.Disabled, LateUpcards = 0, MaxShoes = shoesPerBatch,
    Coverage = [new(Signal: CountKey.Rounded, DepthWidth: 312)] };
var scenario = new SimulationScenario("benchmark", config, seed, 54, new(SimulationTargetKind.MinimumDealerRounds, target));
var bins = new SortedDictionary<int, (BigInteger Rounds, BigInteger Original, BigInteger Split, BigInteger[] Moments)>();
var watch = Stopwatch.StartNew();
var result = (await new SimulationRunner().RunAsync([scenario], new(workers, shoesPerBatch), (_, batch) =>
{
    foreach (var row in batch.Players.Single().Rows)
    {
        if (row.Key.Activity != 1 || row.Key.Count is not int count)
            throw new InvalidOperationException("Unexpected result bucket.");
        if (!bins.TryGetValue(count, out var bin)) bin = (0, 0, 0, new BigInteger[row.Moments.Length]);
        bin.Rounds += row.Rounds;
        bin.Original += row.OriginalHands;
        bin.Split += row.SplitHands;
        for (int i = 0; i < bin.Moments.Length; i++) bin.Moments[i] += (BigInteger)row.Moments[i];
        bins[count] = bin;
    }
})).Single();
watch.Stop();
if (result.Status != SimulationStatus.Completed) throw new InvalidOperationException(result.Error?.ToString() ?? result.Status.ToString());
var canonical = new StringBuilder();
foreach (var (count, bin) in bins)
{
    canonical.Append(FormattableString.Invariant($"{count}:{bin.Rounds}:{bin.Original}:{bin.Split}"));
    foreach (var moment in bin.Moments) canonical.Append(':').Append(moment.ToString(CultureInfo.InvariantCulture));
    canonical.Append('\n');
}
string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
using var process = Process.GetCurrentProcess();
process.Refresh();
Console.WriteLine(FormattableString.Invariant($"seed={seed} workers={workers} target={target} rounds={result.DealerRounds} batches={result.Batches} elapsed_s={watch.Elapsed.TotalSeconds:F3} rounds_per_s={result.DealerRounds / watch.Elapsed.TotalSeconds:F0} peak_working_set_bytes={process.PeakWorkingSet64} sha256={fingerprint}"));
return 0;
