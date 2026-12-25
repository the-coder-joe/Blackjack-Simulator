using System.Globalization;
using System.Net;
using System.Text;

namespace Blackjack.Application;

public static class AnalysisReport
{
    public static async Task ExportAsync(RunRepository repo,IReadOnlyList<ComparePin> pins,string path)
    {
        if(pins.Count==0) throw new ArgumentException("Pin at least one ramp.");
        static string E(string? s)=>WebUtility.HtmlEncode(s)??"";
        static string N(double? v,string format="N3")=>v.HasValue && double.IsFinite(v.Value)
            ? v.Value.ToString(format,CultureInfo.InvariantCulture) : "—";
        var html=new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><title>Blackjack simulation report</title>
            <style>
            body{color:#16324b;font:15px/1.55 system-ui;margin:4% auto;padding:0 3%;max-width:980px}
            h1,h2{letter-spacing:-.04em}h2{color:#06746c;border-top:3px solid;padding-top:1em}
            table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}
            td,th{text-align:right;padding:.45em;border-bottom:1px solid #d3dfe5}th{background:#ebf3f6}
            pre,code{white-space:pre-wrap;overflow-wrap:anywhere}tr{break-inside:avoid}
            @media print{section+section{break-before:page}body{font-size:10pt}}
            </style><body><h1>Blackjack simulation report</h1>
            <p>All money in dollars. Each row uses a frozen wager schedule. SE is the grouped standard error of the indicated statistic. Frequency uses original hands. A dash indicates unavailable data.</p>
            """);
        var seen=new HashSet<Guid>();
        foreach(var pin in pins)
        {
            var row=await WorkspaceAnalysis.PricePinAsync(repo,pin).ConfigureAwait(false);
            html.Append($"<section><h2>{E(pin.Name)}</h2><code>Run {pin.RunId} · Player {pin.PlayerId}</code>");
            if(row.Price is not {} p || row.Summary is not {} summary)
            {
                html.Append($"<p>Unavailable. {E(row.Error)}</p></section>");
                continue;
            }
            var h=summary.Run;
            var c=Calculators.Evaluate(p,pin.Bankroll,pin.Hours,pin.Goal,pin.TargetRisk);
            html.Append($"<p>Sample {h.SampleId} · {(seen.Add(h.SampleId)?"First occurrence":"Shared with an earlier row")} · {h.Shoes:N0} shoes · {h.DealerRounds:N0} dealer rounds</p>");
            html.Append($"<h3>Win/hour {N(p.Hourly,"N2")} · SD/hour {N(p.HourlySd,"N2")} · Advantage {N(p.Edge,"P3")}</h3>");
            html.Append($"<p>Bankroll {N(pin.Bankroll,"N2")} · {N(pin.HandsPerHour,"N1")} original hands/hour · Modeled ruin {N(c.Ruin,"P3")} · Goal {N(pin.Goal)} within {N(pin.Hours)} hours before ruin {N(c.GoalBeforeRuinAndLimit,"P3")}</p>");
            html.Append($"<p>Profit {N(p.Profit,"N2")} · Mean {N(p.Mean)} · Variance {N(p.Variance)} · SE {N(p.StandardError)} {E(p.UncertaintyUnavailableReason)}</p>");
            html.Append($"<p>Win/hour SE {N(p.HourlyStandardError)} · SD per original hand {N(p.HandSd)} · Advantage SE {N(p.EdgeStandardError,"P3")}</p>");
            html.Append($"<p>Positive played rounds {N(p.Signs?.PositiveFraction,"P3")} · SE {N(p.PositiveFractionStandardError,"P3")} · Comparative score {N(c.ComparativeScore)} · SE {N(p.ComparativeScoreStandardError)}</p>");
            if(c.OutcomeInterval is {} range && range.Upper>range.Lower)
            {
                string Points(int radius)=>string.Join(" ",Enumerable.Range(-radius,2*radius+1)
                    .Select(i=>FormattableString.Invariant($"{300+i*3},{105-98*Math.Exp(-.5*i*i/625d):F2}")));
                html.Append($"<h3>Modeled terminal profit over {N(pin.Hours,"N1")} hours</h3>");
                html.Append($"<svg viewBox='0 0 600 130' role='img' aria-label='Normal model with central 95 percent shaded'><polygon fill='#abe2d9' points='153,105 {Points(49)} 447,105'/><polyline points='{Points(100)}' fill='none' stroke='#176c86' stroke-width='2'/><g text-anchor='middle' font-size='12'><text x='153' y='123'>{N(range.Lower,"N2")}</text><text x='300' y='123'>{N((range.Lower+range.Upper)/2,"N2")}</text><text x='447' y='123'>{N(range.Upper,"N2")}</text></g></svg>");
                html.Append("<p>The shaded area covers the central 95% of modeled outcomes without stopping. It does not measure uncertainty in the estimated win rate.</p>");
            }
            html.Append("<table><thead><tr><th>Count</th><th>Rounds</th><th>Hands</th><th>Frequency</th><th>Profit</th><th>Edge</th><th>Edge SE</th><th>Mean SE</th></tr></thead><tbody>");
            foreach(var cell in p.Counts.Where(x=>x.Metrics.Opportunities>0))
            {
                var m=cell.Metrics;
                var label=cell.Count switch { -20=>"≤−20",20=>"≥20",null=>"Unmapped",_=>cell.Count.ToString() };
                html.Append($"<tr><td>{label}</td><td>{m.DealerRounds:N0}</td><td>{m.Hands:N0}</td><td>{N(cell.HandFrequency,"P3")}</td><td>{N(m.Profit,"N2")}</td><td>{N(m.Edge,"P3")}</td><td>{N(m.EdgeStandardError,"P3")}</td><td>{N(m.StandardError)}</td></tr>");
            }
            html.Append($"</tbody></table><p>{E(c.Assumptions)}</p><h3>Reproduction details</h3>");
            var inputs=new { pin.AdditionalRuns,h.Config,h.Settings,h.Target,h.Reason,h.EngineVersion,h.RulesVersion,h.StrategyVersion,h.CountVersion,
                h.GeneratorVersion,h.ShuffleVersion,h.TemplateVersion,FirstBatch=summary.Replay[0].Identity,LastBatch=summary.Replay[^1].Identity,
                pin.AnalysisVersion,pin.Bankroll,pin.Goal,pin.Hours,pin.HandsPerHour,pin.TargetRisk,pin.Ramp };
            html.Append("<pre>"+E(System.Text.Json.JsonSerializer.Serialize(inputs,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}))+"</pre></section>");
        }
        await File.WriteAllTextAsync(path,html.Append("</body></html>").ToString()).ConfigureAwait(false);
    }
}
