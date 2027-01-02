using Blabbo.Core.Runtime;

namespace Blabbo.Web.Pages.Agents;

public sealed record ReplayMetrics(string Outcome, long Milliseconds, long Tokens, decimal? Cost,
    int Sources, int Citations, string Intent)
{
    public string? Model { get; init; }
    public int? Searches { get; init; }
    public decimal? ModelCost { get; init; }
    public string? Pricing { get; init; }
    public static ReplayMetrics From(TraceReport d) => new(d.Outcome, d.TotalMs,
        d.Calls.Sum(c => (long)c.Input + c.Output), TracePanel.EstimateFor(d), d.Sources, d.Citations, d.Intent)
    {
        Model = d.Calls.Count > 0 && d.Calls.All(c => c.Model == d.Calls[0].Model) ? d.Calls[0].Model : null,
        Searches = d.Searches, ModelCost = TracePanel.ModelCost(d), Pricing = ComparisonPrice.Version
    };
}

public sealed record ReplayStep(Guid Turn, string Question, ReplayMetrics? Baseline);
public sealed record ReplayDefinition(string Name, Guid Conversation, ReplayStep[] Steps, string Expect,
    string? Phrase, Guid[] Required);
public sealed record ReplayResult(DateTime RanUtc, string Revision, ReplayMetrics[] Metrics, string[] Failures,
    string[] Changes)
{
    public string? UsageSummary { get; init; }
    public string? Snapshot { get; init; }
    public string Status => Failures.Length > 0 ? "Failed" : Changes.Length > 0 ? "Review" : "Passed";

    public static ReplayResult Evaluate(ReplayDefinition test, TraceReport[] reports, string answer, Guid[] cited)
    {
        if (reports.Length == 0 || reports.Length != test.Steps.Length) throw new ArgumentException("Incomplete replay.");
        var failures = new List<string>();
        var changes = new List<string>();
        var metrics = reports.Select(ReplayMetrics.From).ToArray();
        for (var i = 0; i < reports.Length; i++)
        {
            var d = reports[i];
            var current = metrics[i];
            if (d.SearchIssue != null || d.Outcome is not ("grounded" or "no_evidence" or "uncited" or "clarify"))
                failures.Add($"Turn {i+1} · {TracePanel.Explain(d.SearchIssue ?? d.Outcome).Title}");
            if (test.Steps[i].Baseline is not { } old) continue;
            if (old.Outcome == "grounded" && current.Outcome != "grounded")
                changes.Add($"Turn {i+1} lost a previously cited answer.");
            if (old.Milliseconds > 0 && current.Milliseconds > old.Milliseconds * 1.25m)
                changes.Add($"Turn {i+1} took over 25% longer.");
            if (old.Cost is > 0 && current.Cost > old.Cost * 1.25m)
                changes.Add($"Turn {i+1} cost over 25% more by estimate.");
        }
        var last = reports[^1];
        if (test.Expect == "abstain")
        {
            if (last.Outcome is not ("no_evidence" or "uncited") || last.Citations != 0)
                failures.Add("Expected a documentation fallback without citations.");
        }
        else
        {
            if (last.Outcome != "grounded" || last.Citations == 0) failures.Add("Expected a cited answer.");
            if (test.Phrase is { Length: > 0 } phrase && !answer.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                failures.Add("The required phrase was missing.");
            if (test.Required.Except(cited).Any()) failures.Add("A required source was not cited.");
        }
        return new(DateTime.UtcNow, last.Revision, metrics, failures.ToArray(), changes.ToArray());
    }
}
