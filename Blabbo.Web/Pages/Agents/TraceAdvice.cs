using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;

namespace Blabbo.Web.Pages.Agents;

// Compute from existing metrics on read. Never look at prompts, tool payloads or source names.
public sealed record TraceAdvice(string Finding, string NextStep, string? Destination = null)
{
    public static IEnumerable<TraceAdvice> Inspect(TraceReport d, KnowledgeInspection? detail)
    {
        if (d.SearchIssue is { } issue && issue != d.Outcome)
        {
            var (title, advice) = TracePanel.Explain(issue);
            yield return new($"Search issue · {title}", advice ?? "Check the library status.", Target(issue));
        }
        if (d.ToolErrors > 0)
            yield return new($"Tool errors recorded · {d.ToolErrors}",
                "Review the assigned tools, their inputs and connection settings. Check whether an action completed before retrying it.", "Tools");
        if (d.Intent == "New topic" && d.Prior > 0)
            yield return new("Treated as a new topic",
                "If you intended a follow-up, name the subject from the previous answer and compare the interpretation.", "Test knowledge");
        if (detail is { OutsideWindow: > 0 })
            yield return new("Earlier history left out",
                "Some exchanges fell outside the context window. Include the relevant facts in the next question.", "Test knowledge");
        if (d.Clipped > 0 || detail?.History.Any(h => h.Clipped) == true)
            yield return new("Shortened history",
                "Check which exchanges were clipped. Repeat the specific detail the follow-up depends on.", "Test knowledge");
        if (detail is { Submitted: true } && detail.History.Any(h => h.Answer == "Question only (answer withheld)"))
            yield return new("Earlier answer withheld",
                "Check the current source approvals and ask the original question again before continuing.", "Knowledge");
        if (detail is { InvalidCitations: > 0 })
            yield return new("Unmatched citation references",
                "Some references did not match selected passages. Verify each claim against the cited material.", "Knowledge");
        if (d.Outcome == "grounded" && detail is { Budget: > 0 } && d.EvidenceChars * 100L >= detail.Budget * 95L)
            yield return new(d.EvidenceChars >= detail.Budget ? "Evidence budget full" : "Evidence budget nearly full",
                "If the answer missed a detail, narrow the question or check whether a more specific source is available.", "Knowledge");

        var retries = d.Calls.Count(c => c.Retry != null);
        if (retries > 0)
        {
            // Only dedicated retry stages can be timed separately from the first attempt.
            var ms = d.Stages.Where(s => s.Name is "Retry edit" or "Retry with focused evidence").Sum(s => s.Milliseconds);
            var timing = ms > 0 ? $" · {ms:N0} ms in dedicated retry stages" : "";
            var (step, target) = d.Calls.Last(c => c.Retry != null).Retry switch
            {
                "Missing citation" => ("The first answer lacked a usable citation. Check whether an approved source directly covers the question.", "Knowledge"),
                "Expansion length" => ("The rewrite missed the requested length. Try a smaller edit or specify the section to expand.", "Test knowledge"),
                "Output limit" => ("The first response reached its limit. Ask for less at once or review maximum output tokens.", "Model"),
                "Invalid classification" => ("The follow-up needed another interpretation attempt. Try naming the topic explicitly.", "Test knowledge"),
                _ => ("Compare the model requests and timeline. Check provider availability if this recurs.", (string?)null)
            };
            yield return new($"Model retries · {retries}{timing}", step, target);
        }
    }

    public static string? Target(string outcome) => outcome switch
    {
        "uncited" or "no_evidence" or "access_changed" or "library_limit" or "unavailable"
            or "retrieval_failed" or "search_timeout" => "Knowledge",
        "clarify" => "Test knowledge",
        "daily_limit" or "rate_limited" => "Message limits",
        "output_limit" or "agent_unavailable" => "Model",
        "iteration_limit" => "Tools",
        _ => null
    };
}
