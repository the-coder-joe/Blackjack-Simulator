using System.Security.Cryptography;

namespace Blackjack.Application;

// A view over saved samples. Never publish this synthetic header as a new simulation.
public static class CombinedSample
{
    public static async Task<SavedRun> OpenAsync(RunRepository repo,Guid primary,
        IReadOnlyList<Guid> additional,CancellationToken cancellationToken=default)
    {
        var ids=new[]{primary}.Concat(additional).ToArray();
        if(ids.Distinct().Count()!=ids.Length) throw new InvalidDataException("A run cannot be pooled with itself.");
        var first=await repo.OpenAsync(primary,cancellationToken:cancellationToken).ConfigureAwait(false);
        if(ids.Length==1) return first;
        var original=first.Summary.Run;
        var specification=RunRepository.SpecificationId(original);
        var streams=new HashSet<ulong>();
        var samples=new HashSet<Guid>();
        var replay=new List<BatchHeader>();
        var data=new List<StoredPlayer>();
        ulong shoes=0,rounds=0,nextGroup=0;
        foreach(var id in ids)
        {
            var run=id==primary?first:await repo.OpenAsync(id,cancellationToken:cancellationToken).ConfigureAwait(false);
            var h=run.Summary.Run;
            if(!samples.Add(h.SampleId) || h.SampleId==Guid.Empty)
                throw new InvalidDataException("Missing or duplicate sample identity.");
            if(RunRepository.SpecificationId(h)!=specification || h.Scale!=original.Scale ||
                !h.Config.Coverage.SequenceEqual(original.Config.Coverage) ||
                !h.Players.Select(p=>p.Precision).SequenceEqual(original.Players.Select(p=>p.Precision)))
                throw new InvalidDataException("Combining requires identical games, coverage, precision and payout scales.");
            var remap=h.Players.ToDictionary(p=>p.PlayerId,p=>original.Players.Single(a=>a.Coverage.Player==p.Coverage.Player).PlayerId);
            var groups=new Dictionary<ulong,ulong>();
            var index=new Dictionary<ulong,ulong>();
            foreach(var batch in run.Summary.Replay)
            {
                var b=batch.Identity;
                if(!streams.Add(b.Stream)) throw new InvalidDataException("Random streams overlap. Use a different first stream for the new run.");
                if(!groups.TryGetValue(b.Group,out var group)) groups[b.Group]=group=nextGroup++;
                index.Add(b.Batch,(ulong)replay.Count);
                replay.Add(new(b with {Batch=(ulong)replay.Count,Group=group},batch.DealerRounds,
                    batch.Opportunities.ToDictionary(p=>remap[p.Key],p=>p.Value)));
            }
            data.AddRange(run.Data.Select(d=>d with {Batch=index[d.Batch]}));
            shoes=checked(shoes+h.Shoes);
            rounds=checked(rounds+h.DealerRounds);
        }
        var hash=SHA256.HashData(samples.Order().SelectMany(s=>s.ToByteArray()).ToArray());
        var header=original with { SampleId=new Guid(hash.AsSpan(0,16)), Shoes=shoes,DealerRounds=rounds,
            Reason="Combined", Target=new(SimulationTargetKind.Shoes,shoes) };
        return new(new(Guid.Empty,header,replay.ToArray()),data.ToArray());
    }
}
