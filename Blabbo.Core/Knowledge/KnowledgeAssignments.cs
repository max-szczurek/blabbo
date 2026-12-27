using System.Globalization;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record KnowledgeSelection(IReadOnlyList<Guid> Libraries, bool Required,
    IReadOnlyList<KnowledgeSourceApproval>? VisitorSources = null, bool VisitorApprovalNeedsReview = false,
    IReadOnlyList<Guid>? VisitorSourcesNeedingReview = null);

public sealed record KnowledgeSourceApproval(Guid SourceId, int SourceVersion)
{
    public string FormValue => $"{SourceId:N}:source:{SourceVersion.ToString(CultureInfo.InvariantCulture)}";

    public static KnowledgeSourceApproval? Parse(string value)
    {
        var fields = value.Split(':', 3);
        return fields.Length == 3 && fields[1] == "source" && Guid.TryParseExact(fields[0], "N", out var id)
            && int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? new(id, version) : null;
    }
}

public sealed class KnowledgeAssignments(BlabboDbContext db, AgentDraftService drafts, KnowledgeOptions options)
{
    public async Task<Agent?> WorkingAsync(Guid accountId, Guid rootId, CancellationToken ct) =>
        await drafts.FindAsync(accountId, rootId, ct)
        ?? await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.AccountId == accountId && a.Id == rootId
            && a.DraftOfId == null && a.DeletedUtc == null, ct);

    public async Task<KnowledgeSelection> LoadAsync(Agent working, CancellationToken ct)
    {
        var links = await (from link in db.AgentKnowledgeLibraries.AsNoTracking()
            join library in db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                on new { link.AccountId, link.LibraryId } equals new { library.AccountId, LibraryId = library.Id }
            where link.AccountId == working.AccountId && link.AgentId == working.Id
            select new { link, library }).ToListAsync(ct);
        var selected = new List<KnowledgeSourceApproval>();
        var changed = new List<Guid>();
        var needsReview = false;
        foreach (var entry in links)
        {
            var grants = KnowledgeSourceGrant.Read(entry.link.VisitorSourceGrantsJson);
            foreach (var grant in grants)
            {
                if (entry.library.Sources.Any(s => s.VisitorEligible && grant.Covers(s) && KnowledgeVisitorAccess.IsIndexed(s)))
                    selected.Add(new(grant.SourceId, grant.SourceVersion));
                else changed.Add(grant.SourceId);
            }
            // Existing expired library grants are a review hint, never a permission.
            if (grants.Length == 0 && entry.link.VisitorGrantId != null) needsReview = true;
        }
        return new(links.Select(a => a.link.LibraryId).ToArray(), working.KnowledgeRequired,
            selected, needsReview || changed.Count > 0, changed);
    }

    // Change exactly one reviewed version. Never discard an unresolved approval
    // when translating a targeted edit into the complete draft selection.
    public Task<IReadOnlyList<string>> SaveApprovalAsync(Agent working, Guid rootId, KnowledgeSelection selection,
        KnowledgeSourceApproval source, bool approved, CancellationToken ct)
    {
        var current = selection.VisitorSources ?? [];
        if (selection.VisitorApprovalNeedsReview || (!approved && !current.Contains(source)))
            return Task.FromResult<IReadOnlyList<string>>(["Review the current source versions before changing this approval."]);
        return SaveAsync(working.AccountId, rootId, working.ConcurrencyStamp, selection.Libraries,
            selection.Required, ct, approved ? current.Append(source) : current.Where(x => x != source));
    }

    public Task<IReadOnlyList<string>> SaveAsync(Guid accountId, Guid rootId, byte[]? revision,
        IEnumerable<Guid> libraries, bool required, CancellationToken ct, IEnumerable<KnowledgeSourceApproval>? visitorSources = null)
    {
        if (!options.Allows(accountId)) throw new KeyNotFoundException();
        var ids = libraries.Distinct().Take(4).ToArray();
        if (ids.Length > 3) return Task.FromResult<IReadOnlyList<string>>(["Choose up to three libraries."]);
        if (required && ids.Length == 0) return Task.FromResult<IReadOnlyList<string>>(["Assign a library before requiring sources."]);
        var approvals = (visitorSources ?? []).Distinct().Take(16).ToArray();
        if (approvals.Length > 15)
            return Task.FromResult<IReadOnlyList<string>>(["Choose up to fifteen visitor sources."]);
        return drafts.SaveAssignmentsAsync(accountId, rootId, revision,
            workingId => ReplaceAsync(accountId, workingId, ids, required, approvals, ct), ct, System.Data.IsolationLevel.Serializable);
    }

    internal async Task<IReadOnlyList<string>> ReplaceAsync(Guid accountId, Guid workingId, Guid[] ids, bool required,
        KnowledgeSourceApproval[] approvals, CancellationToken ct)
    {
        var libraries = await db.KnowledgeLibraries.AsTracking().Include(l => l.Sources)
            .Where(l => l.AccountId == accountId && l.State != "Deleting" && ids.Contains(l.Id)).ToListAsync(ct);
        if (libraries.Count != ids.Length) return ["A selected library is unavailable."];

        var available = libraries.SelectMany(l => l.Sources
            .Where(s => KnowledgeVisitorAccess.CanApprove(l, s))
            .Select(s => new KnowledgeSourceApproval(s.Id, s.ApprovalVersion))).ToHashSet();
        if (!available.IsSupersetOf(approvals))
            return ["Choose ready sources from assigned libraries. If a source changed, reload the page and review it again."];

        var working = await db.Agents.SingleAsync(a => a.AccountId == accountId && a.Id == workingId, ct);
        var current = await db.AgentKnowledgeLibraries.Where(l => l.AccountId == accountId && l.AgentId == workingId).ToListAsync(ct);
        db.AgentKnowledgeLibraries.RemoveRange(current.Where(a => !ids.Contains(a.LibraryId)));
        var approved = approvals.Select(a => a.SourceId).ToHashSet();
        foreach (var library in libraries)
        {
            var link = current.SingleOrDefault(a => a.LibraryId == library.Id);
            if (link is null)
            {
                link = new() { AccountId = accountId, AgentId = workingId, LibraryId = library.Id };
                db.AgentKnowledgeLibraries.Add(link);
            }
            // The draft transaction commits the compatibility bit and exact
            // versioned approval together. A failed save cannot open access.
            foreach (var source in library.Sources.Where(s => approved.Contains(s.Id)))
                KnowledgeVisitorAccess.ChangeBarrier(library, source, true);
            var existing = KnowledgeSourceGrant.Read(link.VisitorSourceGrantsJson).ToDictionary(grant => grant.SourceId);
            var grants = library.Sources.Where(s => approved.Contains(s.Id)).OrderBy(s => s.Id)
                .Select(s => existing.TryGetValue(s.Id, out var grant) && grant.Covers(s)
                    ? grant : new KnowledgeSourceGrant(s.Id, s.ApprovalVersion, Guid.NewGuid(), s.DocumentKey)).ToArray();
            link.VisitorSourceGrantsJson = grants.Length == 0 ? null : JsonSerializer.Serialize(grants);

            // Keep the library-level snapshot for older conversation records.
            var sourceIds = grants.Select(g => g.SourceId).ToArray();
            var json = sourceIds.Length == 0 ? null : JsonSerializer.Serialize(sourceIds);
            if (link.VisitorSourceSetVersion != library.SourceSetVersion || link.VisitorSourcesJson != json)
                link.VisitorGrantId = json is null ? null : Guid.NewGuid();
            link.VisitorSourceSetVersion = library.SourceSetVersion;
            link.VisitorSourcesJson = json;
        }
        working.KnowledgeRequired = required;
        return [];
    }
}
