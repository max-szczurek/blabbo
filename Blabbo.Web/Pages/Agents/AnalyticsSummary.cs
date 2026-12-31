using Blabbo.Core.Runtime;

namespace Blabbo.Web.Pages.Agents;

public sealed class MetricBucket
{
    public DateOnly Day { get; init; }
    public string Outcome { get; init; } = "";
    public int FirstBucket { get; init; }
    public int TotalBucket { get; init; }
    public long Requests { get; init; }
    public long Accepted { get; init; }
    public long Rejections { get; init; }
    public long Calls { get; init; }
    public long Retries { get; init; }
    public long Inputs { get; init; }
    public long Outputs { get; init; }
}

public sealed class AnalyticsSummary(IReadOnlyList<MetricBucket> rows)
{
    public long Accepted => rows.Sum(r => r.Accepted);
    public long Requests => rows.Sum(r => r.Requests);
    public long Cited => rows.Where(r => r.Outcome == "grounded").Sum(r => r.Accepted);
    public long Eligible => rows.Where(r => r.Outcome is "grounded" or "uncited" or "no_evidence").Sum(r => r.Accepted);
    public string Rate => Eligible == 0 ? "—" : $"{100m * Cited / Eligible:0.#}%";
    public IEnumerable<(string Name, long Count)> Outcomes(bool blocked) =>
        rows.GroupBy(r => r.Outcome)
            .Select(g => (Name: g.Key.Replace('_', ' '), Count: g.Sum(r => blocked ? r.Rejections : r.Requests - r.Rejections)))
            .Where(x => x.Count > 0).OrderByDescending(x => x.Count);

    // Nearest rank over accepted turns. A zero bucket is the slowest bin.
    public string Latency(bool first, int percentile)
    {
        var bins = rows.GroupBy(r => first ? r.FirstBucket : r.TotalBucket)
            .Where(g => g.Key >= 0).OrderBy(g => g.Key == 0 ? int.MaxValue : g.Key)
            .Select(g => (g.Key, Count: g.Sum(r => r.Accepted))).Where(b => b.Count > 0).ToList();
        var rank = Math.Ceiling(bins.Sum(b => b.Count) * percentile / 100m);
        foreach (var bin in bins)
            if ((rank -= bin.Count) <= 0)
                return bin.Key == 0 ? ">120 s" : bin.Key < 1000 ? $"≤{bin.Key} ms" : $"≤{bin.Key / 1000} s";
        return "—";
    }

    public IEnumerable<(string Label, string Value)> Measures()
    {
        yield return ("Accepted turns", Accepted.ToString("N0"));
        yield return ("Cited answers", $"{Rate} ({Cited}/{Eligible})");
        yield return ("Quota rejections", rows.Sum(r => r.Rejections).ToString("N0"));
        yield return ("First text · p50 / p95", $"{Latency(true,50)} / {Latency(true,95)}");
        yield return ("Completion · p50 / p95", $"{Latency(false,50)} / {Latency(false,95)}");
        yield return ("Calls / retries", $"{rows.Sum(r => r.Calls):N0} / {rows.Sum(r => r.Retries):N0}");
        yield return ("Input tokens", rows.Sum(r => r.Inputs).ToString("N0"));
        yield return ("Output tokens", rows.Sum(r => r.Outputs).ToString("N0"));
    }
}

public sealed class DiagnosticSample
{
    private readonly HashSet<Guid> conversations = [];
    public int Conversations => conversations.Count;
    public int Count { get; private set; }
    public int Priced { get; private set; }
    public decimal Cost { get; private set; }
    public Guid? Latest { get; private set; }

    public void Add(Guid id, Guid? conversation, TraceReport? report)
    {
        Count++;
        if (report == null) return;
        Latest ??= id;
        if (conversation.HasValue && report.Mode != "Host-managed") conversations.Add(conversation.Value);
        if (TracePanel.EstimateFor(report) is decimal cost)
        {
            Cost += cost;
            Priced++;
        }
    }
}
