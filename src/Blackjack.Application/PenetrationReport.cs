using System.Globalization;
using System.Net;
using System.Text;

namespace Blackjack.Application;

public static class PenetrationReport
{
    sealed record Point(int Cut,Guid Run,PriceResult Frozen,OptimizationResult Fit,double? N0);

    public static async Task ExportAsync(RunRepository repository, Guid source, int player,
        BetRamp ramp, OptimizationSettings settings, string path, CancellationToken token=default)
    {
        var all=await repository.FindAsync(cancellationToken:token).ConfigureAwait(false);
        var baseline=all.Single(e=>e.Summary.Run.RunId==source).Summary.Run;
        if(baseline.Config.FixedRounds!=0) throw new ArgumentException("Select a cut-card run.");
        var points=new List<Point>();
        var errors=new List<string>();
        // Keep every other deal setting fixed. Select the largest compatible
        // sample for each actual cut, retaining the source at its own cut.
        foreach(var group in all.GroupBy(e=>e.Summary.Run.Config.Cut).OrderByDescending(g=>g.Key))
        {
            token.ThrowIfCancellationRequested();
            var draft=baseline.Config with { Cut=group.Key,Coverage=[new(player)] };
            var match=WorkspaceAnalysis.Match(draft,group,source,ramp:ramp);
            if(match==null) continue;
            var h=match.Summary.Run;
            var id=h.Players.Single(p=>p.Coverage.Player==player).PlayerId;
            var run=await repository.OpenAsync(h.RunId,id,cancellationToken:token).ConfigureAwait(false);
            var price=Pricing.Evaluate(run,id,ramp,settings.HandsPerHour);
            if(price.UnavailableReason!=null) { errors.Add($"Cut {h.Config.Cut} · {price.UnavailableReason}"); continue; }
            var fit=Optimization.Optimize(run,id,settings);
            errors.AddRange(fit.Issues.Select(message=>$"Cut {h.Config.Cut} · {message}"));
            points.Add(new(group.Key,h.RunId,price,fit,price.Mean>0?price.Variance/(price.Mean*price.Mean):null));
        }
        if(points.Count==0) throw new InvalidDataException("No compatible cut-card samples.");
        static string F(double? n,string format="N2")=>n is double v && double.IsFinite(v)?v.ToString(format,CultureInfo.InvariantCulture):"—";
        var html=new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><title>Penetration study</title>
            <style>body{font:15px/1.5 system-ui;color:#142e48;max-width:1100px;margin:auto;padding:3%}td,th{padding:.5em;border-bottom:1px solid #d0dbe3;text-align:right}svg{max-height:260px;width:100%}section{break-inside:avoid}pre{white-space:pre-wrap;overflow-wrap:anywhere}</style>
            <h1>Penetration study</h1><p>Each point is a saved run at its actual cut. Greater penetration is to the right. Circles show the frozen schedule. Orange squares show a new chip fit at each cut, only where the risk target was met. SCORE uses the separate continuous benchmark. Estimates use the same observations for fitting and evaluation.</p>
            """);
        int min=points.Min(p=>p.Cut),max=points.Max(p=>p.Cut);
        void Chart(string title,Func<Point,double?> first,Func<Point,double?>? second=null)
        {
            var values=points.SelectMany(p=>new[]{first(p),second?.Invoke(p)}).OfType<double>().Where(double.IsFinite).ToArray();
            if(values.Length==0) return;
            var lo=values.Min();var hi=values.Max();
            html.Append($"<section><h2>{title}</h2><svg viewBox='0 0 800 190' role='img' aria-label='{title} by cut'><path d='M92 12 V160 H770' stroke='#92a5b9' fill='none'/>");
            html.Append($"<text x='0' y='23'>{F(hi)}</text><text x='0' y='160'>{F(lo)}</text>");
            foreach(var p in points)
            {
                int x=min==max?430:100+(max-p.Cut)*660/(max-min);
                void Dot(double? v,bool optimized)
                {
                    if(!v.HasValue || !double.IsFinite(v.Value)) return;
                    int y=hi==lo?86:155-(int)(140*(v.Value-lo)/(hi-lo));
                    var tip=$"<title>Cut {p.Cut} · {F(v,"N4")}</title>";
                    html.Append(optimized?$"<rect x='{x-4}' y='{y-4}' width='8' height='8' fill='#cc561d'>{tip}</rect>":
                        $"<circle cx='{x}' cy='{y}' r='5' fill='#00796e'>{tip}</circle>");
                }
                Dot(first(p),false); Dot(second?.Invoke(p),true);
                if(points.Count<14 || p.Cut==min || p.Cut==max) html.Append($"<text x='{x}' y='182' text-anchor='middle'>{p.Cut}</text>");
            }
            html.Append("</svg></section>");
        }
        static PriceResult? Chip(Point p)=>p.Fit.MeetsTarget==true?p.Fit.Price:null;
        Chart("Win per hour",p=>p.Frozen.Hourly,p=>Chip(p)?.Hourly);
        Chart("Advantage (%)",p=>100*p.Frozen.Edge,p=>100*Chip(p)?.Edge);
        Chart("N₀ in opportunities",p=>p.N0);
        Chart("Benchmark SCORE",p=>p.Fit.StandardizedScore);
        html.Append("<table><tr><th>Cards cut</th><th>Penetration</th><th>Win/hr</th><th>Fit/hr</th><th>Advantage</th><th>N₀</th><th>SCORE</th><th>Run</th></tr>");
        foreach(var p in points)
            html.Append($"<tr><td>{p.Cut}</td><td>{F(1-p.Cut/(52d*baseline.Config.Decks),"P2")}</td><td>{F(p.Frozen.Hourly)}</td><td>{F(Chip(p)?.Hourly)}</td><td>{F(p.Frozen.Edge,"P3")}</td><td>{F(p.N0,"N0")}</td><td>{F(p.Fit.StandardizedScore)}</td><td>{p.Run}</td></tr>");
        html.Append("</table>");
        foreach(var error in errors) html.Append("<p>"+WebUtility.HtmlEncode(error)+"</p>");
        html.Append("<pre>"+WebUtility.HtmlEncode(System.Text.Json.JsonSerializer.Serialize(new{player,ramp,settings}))+"</pre></html>");
        await File.WriteAllTextAsync(path,html.ToString(),token).ConfigureAwait(false);
    }
}
