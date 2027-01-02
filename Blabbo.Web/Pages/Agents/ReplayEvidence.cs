using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

internal static class ReplayQueries
{
    // List, picker and suite preflight pages never need potentially large reply payloads.
    public static IQueryable<RegressionCase> WithoutEvidence(this IQueryable<RegressionCase> query) =>
        query.Select(t => new RegressionCase { Id = t.Id, AccountId = t.AccountId, AgentId = t.AgentId,
            CreatedUtc = t.CreatedUtc, ProtectedDefinition = t.ProtectedDefinition, ProtectedResult = t.ProtectedResult });
}

internal sealed record ReplayCitation(Guid? Source, CitationSource Citation)
{
    // File citations never get a link. Drop query strings, credentials and fragments.
    internal static CitationSource Public(CitationSource citation)
    {
        var url = citation.Kind != "knowledge-file" && Uri.TryCreate(citation.Url, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.Query.Length == 0
            ? uri.GetLeftPart(UriPartial.Path) : "";
        return citation with { Url = url };
    }
}

public sealed partial class SavedReplay
{
    private sealed record Answer(string Text, ReplayCitation[] Sources);
    private sealed record Evidence(DateTime RanUtc, string Snapshot, Answer[] Turns);
    private const int MaxBytes = 128 * 1024;

    internal void SetResult(RegressionCase row, ReplayResult result, List<KnowledgeReply> replies)
    {
        row.ProtectedResult = Protect(row, result);
        row.ProtectedEvidence = null;
        row.EvidenceExpiresUtc = null;
        if (!config.GetValue("Blabbo:ReplayEvidence:Write", true) || result.Snapshot == null ||
            replies.Count is 0 or > 5 || replies.Count != result.Metrics.Length) return;
        var turns = replies.Select(r => new Answer(r.DisplayText, r.Sources.Select(s =>
            new ReplayCitation(s.KnowledgeSourceId, ReplayCitation.Public(s))).ToArray())).ToArray();
        var payload = new Evidence(result.RanUtc, result.Snapshot, turns);
        // Never keep a partial answer or an excerpt detached from its reference.
        if (JsonSerializer.SerializeToUtf8Bytes(payload).Length > MaxBytes) return;
        row.ProtectedEvidence = Protect(row, payload);
        row.EvidenceExpiresUtc = result.RanUtc.AddDays(30);
    }

    internal async Task<bool> SaveResultAsync(RegressionCase row, ReplayResult result, List<KnowledgeReply> replies,
        CancellationToken ct)
    {
        SetResult(row, result, replies);
        return await db.RegressionCases.Where(t => t.Id == row.Id && t.AgentId == row.AgentId && t.AccountId == row.AccountId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ProtectedResult, row.ProtectedResult)
                .SetProperty(t => t.ProtectedEvidence, row.ProtectedEvidence)
                .SetProperty(t => t.EvidenceExpiresUtc, row.EvidenceExpiresUtc), ct) == 1;
    }

    internal async Task<(List<KnowledgeReply> Answers, string Notice)> RestoreAsync(RegressionCase row,
        ReplayResult result, Agent target, string snapshot, CancellationToken ct)
    {
        const string hidden = "Answer hidden because the configuration, source access or source version changed.";
        if (!config.GetValue("Blabbo:ReplayEvidence:Read", true)) return ([], "Saved answer display is disabled.");
        if (row.ProtectedEvidence == null || row.EvidenceExpiresUtc == null)
            return ([], "Only metrics are available. The answer was not retained or has expired.");
        if (row.EvidenceExpiresUtc <= DateTime.UtcNow || result.RanUtc.AddDays(30) <= DateTime.UtcNow)
            return ([], "The saved answer and excerpts have expired.");
        if (row.AccountId != target.AccountId || row.AgentId != (target.DraftOfId ?? target.Id) ||
            result.Snapshot != snapshot) return ([], hidden);
        var evidence = Read<Evidence>(row, row.ProtectedEvidence);
        if (evidence == null || evidence.Snapshot != snapshot || evidence.RanUtc != result.RanUtc ||
            evidence.Turns.Length != result.Metrics.Length) return ([], "Saved evidence unavailable. Metrics are still available.");

        var sources = await (from s in db.KnowledgeSources.AsNoTracking()
            join l in db.KnowledgeLibraries on s.LibraryId equals l.Id
            where s.AccountId == row.AccountId && l.AccountId == row.AccountId && l.State == "Ready" &&
                l.KnowledgeBaseId != null && !s.SyncQueued && s.SyncFailure == null && l.ReplacementSourceId != s.Id &&
                db.AgentKnowledgeLibraries.Any(a => a.AccountId == row.AccountId && a.AgentId == target.Id && a.LibraryId == l.Id)
            select s.Id).ToListAsync(ct);
        if (sources.Count == 0 || evidence.Turns.SelectMany(t => t.Sources)
            .Any(s => s.Source is not Guid id || !sources.Contains(id))) return ([], hidden);
        return (evidence.Turns.Select(t => new KnowledgeReply(t.Text, t.Text,
            t.Sources.Select(s => s.Citation).ToArray())).ToList(),
            $"Private evidence available until {row.EvidenceExpiresUtc:yyyy-MM-dd HH:mm} UTC unless replaced or access changes.");
    }
}
