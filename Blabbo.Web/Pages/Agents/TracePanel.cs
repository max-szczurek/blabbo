using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;

namespace Blabbo.Web.Pages.Agents;

public sealed record TracePanel(TurnDiagnostic Row, bool Open)
{
    public bool CanTest { get; init; }
    public KnowledgeInspection? Detail { get; init; }
    public IReadOnlyDictionary<KnowledgeRead,string> Names { get; init; } = new Dictionary<KnowledgeRead,string>();
    public IReadOnlyDictionary<Guid,string> Questions { get; init; } = new Dictionary<Guid,string>();
    public string? Original { get; init; }
    public TraceReport? Report { get; } = TraceReport.Read(Row.Payload);

    // Same historical assumptions as the three-mode benchmark. Never extrapolate
    // unknown model prices or treat missing usage as zero.
    public decimal? Estimate => EstimateFor(Report);
    public const decimal SearchRate = .001m;
    public static decimal? EstimateFor(TraceReport? report) =>
        ModelCost(report) + report?.Searches * SearchRate;
    public static decimal? ModelCost(TraceReport? report) => report is { Calls.Count: > 0 } d &&
        d.Calls.All(c => c.Complete && c.Model == "claude-haiku-5-5" && c.Write1h == 0)
        ? d.Calls.Sum(c => .10m*c.Input + .50m*c.Output + .01m*c.Read + .125m*c.Write5m) / 1_000_000
            : null;

    public static (string Title, string? Advice) Explain(string outcome) => outcome switch
    {
        "grounded" => ("Answered with citations", null),
        "answered" => ("Answered", null),
        "uncited" => ("No verified citation", "An answer was withheld. Check that an approved document directly answers the question and test it in Preview."),
        "no_evidence" => ("No supporting evidence", "Check whether an assigned source covers the question and is ready. For visitors, verify approval and publication."),
        "clarify" => ("Clarification requested", "Restate the topic or name the item to resolve the reference."),
        "access_changed" => ("Source access changed", "Review the latest approvals before asking again."),
        "library_limit" => ("Library search limit reached", "The library can search again after midnight UTC."),
        "deployment_limit" => ("Site search limit reached", "Review the daily retrieval budget or wait until midnight UTC."),
        "daily_limit" or "rate_limited" => ("Usage limit reached", "Review the agent’s message limits."),
        "output_limit" => ("Response limit reached", "Check maximum output tokens or request a smaller section."),
        "iteration_limit" => ("Tool limit reached", "Check for repeated calls or narrow the request."),
        "awaiting_approval" => ("Waiting for approval", "Review the requested action in chat."),
        "agent_unavailable" => ("Agent unavailable", "Check the credential in Settings and the configured model."),
        "search_timeout" => ("Knowledge search timed out", "Check library readiness and retrieval service health. Try a narrower search."),
        "retrieval_failed" => ("Knowledge search failed", "Check library readiness, source access and retrieval service health."),
        "unavailable" => ("Knowledge unavailable", "Check library readiness, source access and service health."),
        "busy" or "upstream_error" => ("Provider error", "Check provider availability and usage limits."),
        "timeout" => ("Timed out", "Inspect the slowest stage and check external services."),
        "internal_error" => ("Request failed", "Use the trace ID to investigate the failure."),
        _ => ("Interrupted", "Check the connection or retry the question.")
    };
}
