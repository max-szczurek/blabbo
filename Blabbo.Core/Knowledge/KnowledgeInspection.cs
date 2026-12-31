using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

// Never part of the exportable trace. References are resolved only at inspection time.
public sealed record HistoryUse(Guid? TurnId, string Resolver, string Answer, bool Clipped);
public sealed record SourceUse(KnowledgeRead Read, int Retrieved, int Selected, int? Retry);
public sealed class KnowledgeInspection
{
    public string? Query { get; set; }
    public string Route { get; set; } = "No search";
    public int Budget { get; set; }
    public int OutsideWindow { get; set; }
    public bool MoreHistory { get; set; }
    public List<HistoryUse> History { get; set; } = [];
    public List<SourceUse> Sources { get; set; } = [];
    public KnowledgeRead[] Dependencies { get; set; } = [];
    // Null on older traces, incomplete turns and ambiguous provider results.
    public KnowledgeRead[]? Retrieved { get; set; }
    public KnowledgeRead[]? Selected { get; set; }
    public Guid[]? Cited { get; set; }
    public bool Submitted { get; set; }
    public int InvalidCitations { get; set; }

    internal void Context(Exchange[] prior, Exchange[] sent, bool resolved, bool transformed)
    {
        History.Clear();
        for (int i = 0; i < prior.Length; i++)
        {
            var item = prior[i];
            var used = transformed ? i == prior.Length - 1 ? sent.LastOrDefault() : null : sent.ElementAtOrDefault(i);
            static string Content(Exchange x) => x.Answer.Length > 0 ? "Question and answer" :
                x.Reads != null ? "Question only (answer withheld)" : "Question only";
            History.Add(new(item.TurnId, resolved ? Content(item) : "Skipped",
                used == null ? transformed ? "Excluded from edit" : "Not sent" : Content(used),
                item.Clipped || item.OriginalWords.HasValue));
        }
    }

    private static KnowledgeRead[]? Identify(IEnumerable<KnowledgeHit> hits)
    {
        var reads = new HashSet<KnowledgeRead>();
        foreach (var hit in hits)
        {
            if ((hit.Read ?? hit.PreviewSource) is not { SourceId: not null, SourceVersion: not null } read)
                return null;
            reads.Add(read);
        }
        return reads.ToArray();
    }

    internal void Evidence(IEnumerable<KnowledgeHit> returned, IReadOnlyList<KnowledgeHit> selected)
    {
        Retrieved = Identify(returned);
        Selected = Identify(selected);
        foreach (var group in returned.Where(h => h.Read?.SourceId != null).GroupBy(h => h.Read!))
            Sources.Add(new(group.Key, group.Count(), selected.Count(h => h.Read == group.Key), null));
    }

    internal void Focus(IReadOnlyList<KnowledgeHit> retry)
    {
        Selected = Selected != null && Identify(retry) is { } focused ? Selected.Union(focused).ToArray() : null;
        for (int i = 0; i < Sources.Count; i++)
            Sources[i] = Sources[i] with { Retry = retry.Count(h => h.Read == Sources[i].Read) };
    }

    public static async Task<Dictionary<KnowledgeRead, string>> CurrentNamesAsync(BlabboDbContext db,
        Guid account, Guid agent, IEnumerable<KnowledgeInspection> inspections, CancellationToken ct)
    {
        var reads = inspections.SelectMany(d => d.Sources.Select(s => s.Read).Concat(d.Dependencies)).Distinct().ToArray();
        return await ResolveAsync(db, account, agent, reads, false, ct);
    }

    public static async Task<Dictionary<KnowledgeRead,string>> ResolveAsync(BlabboDbContext db,
        Guid account, Guid agent, KnowledgeRead[] reads, bool preview, CancellationToken ct)
    {
        if (reads.Length == 0) return [];
        var ids = reads.Select(r => r.LibraryId).Distinct().ToArray();
        HashSet<KnowledgeRead> current;
        if (preview)
        {
            var revision = await db.Agents.Where(a => a.AccountId == account && a.DeletedUtc == null &&
                    (a.DraftOfId == agent || a.Id == agent))
                .OrderByDescending(a => a.DraftOfId != null).Select(a => a.Id).FirstOrDefaultAsync(ct);
            var libraries = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                .Where(l => l.AccountId == account && ids.Contains(l.Id) && l.State == "Ready" && l.KnowledgeBaseId != null
                    && db.AgentKnowledgeLibraries.Any(a => a.AccountId == account && a.AgentId == revision && a.LibraryId == l.Id))
                .ToListAsync(ct);
            current = libraries.SelectMany(l => l.Sources.Where(KnowledgeVisitorAccess.IsIndexed)
                .Select(s => new KnowledgeRead(l.Id, s.CompletedSyncRequestId, null, s.Id, s.ApprovalVersion))).ToHashSet();
        }
        else current = await KnowledgeVisitorAccess.CurrentReadsAsync(db, account, agent, ids, ct);
        var names = await (from s in db.KnowledgeSources.AsNoTracking()
            join l in db.KnowledgeLibraries on new { s.AccountId, s.LibraryId } equals new { l.AccountId, LibraryId = l.Id }
            where s.AccountId == account && ids.Contains(s.LibraryId)
            select new { s.Id, s.ApprovalVersion, l.Name, s.DocumentName, s.SeedUrl }).ToDictionaryAsync(x => x.Id, ct);
        var result = new Dictionary<KnowledgeRead,string>();
        foreach (var read in reads.Where(current.Contains))
            if (read.SourceId is Guid id && names.TryGetValue(id, out var name) && name.ApprovalVersion == read.SourceVersion)
                result[read] = name.Name + " / " + (name.DocumentName ??
                    (Uri.TryCreate(name.SeedUrl, UriKind.Absolute, out var url) ? url.Host + url.AbsolutePath : "Website"));
        return result;
    }
}
