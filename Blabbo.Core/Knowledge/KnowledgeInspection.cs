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

    internal void Evidence(IEnumerable<KnowledgeHit> returned, IReadOnlyList<KnowledgeHit> selected)
    {
        foreach (var group in returned.Where(h => h.Read?.SourceId != null).GroupBy(h => h.Read!))
            Sources.Add(new(group.Key, group.Count(), selected.Count(h => h.Read == group.Key), null));
    }

    internal void Focus(IReadOnlyList<KnowledgeHit> retry)
    {
        for (int i = 0; i < Sources.Count; i++)
            Sources[i] = Sources[i] with { Retry = retry.Count(h => h.Read == Sources[i].Read) };
    }

    public static async Task<Dictionary<KnowledgeRead, string>> CurrentNamesAsync(BlabboDbContext db,
        Guid account, Guid agent, IEnumerable<KnowledgeInspection> inspections, CancellationToken ct)
    {
        var reads = inspections.SelectMany(d => d.Sources.Select(s => s.Read).Concat(d.Dependencies)).Distinct().ToArray();
        if (reads.Length == 0) return [];
        var ids = reads.Select(r => r.LibraryId).Distinct().ToArray();
        var current = await KnowledgeVisitorAccess.CurrentReadsAsync(db, account, agent, ids, ct);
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
