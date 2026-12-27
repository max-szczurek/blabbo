using System.Linq.Expressions;
using System.Text.Json;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

internal sealed record KnowledgeSourceGrant(Guid SourceId, int SourceVersion, Guid GrantId, string? DocumentKey)
{
    // The object key also changes if a prior app revision accepts an upload during deployment.
    public bool Covers(KnowledgeSource source) => SourceId == source.Id && SourceVersion == source.ApprovalVersion
        && DocumentKey == source.DocumentKey;
    public static KnowledgeSourceGrant[] Read(string? json)
    {
        if (json is null) return [];
        try
        {
            var grants = JsonSerializer.Deserialize<KnowledgeSourceGrant[]>(json);
            return grants is not null && grants.Length <= 5
                && grants.All(g => g is not null && g.SourceId != Guid.Empty && g.GrantId != Guid.Empty && g.SourceVersion >= 0)
                && grants.Select(g => g.SourceId).Distinct().Count() == grants.Length ? grants : [];
        }
        catch (JsonException) { return []; }
    }
}

public static class KnowledgeVisitorAccess
{
    private static readonly Expression<Func<KnowledgeLibrary, bool>> Searchable = library =>
        library.KnowledgeBaseId != null && (library.State == "Ready"
            || library.ReplacementSourceId != null && (library.State == "New" || library.State == "Failed"
                || library.State == "Syncing" && library.SyncSourceId == library.ReplacementSourceId));
    private static readonly Func<KnowledgeLibrary, bool> IsSearchable = Searchable.Compile();

    public static bool CanSearch(KnowledgeLibrary library) => IsSearchable(library);

    internal static IQueryable<KnowledgeLibrary> SearchableLibraries(IQueryable<KnowledgeLibrary> libraries) =>
        libraries.Where(Searchable);

    public static bool IsIndexed(KnowledgeSource source) => source.DataSourceId != null
        && source.LastSuccessfulSyncUtc != null && source.SyncFailure == null && (source.DocumentState is null or "Stored");

    // Readiness to approve is independent of visitor access. Keep the legacy read
    // barrier for old deployments and withdrawn approvals. Never backfill it.
    public static bool CanApprove(KnowledgeLibrary library, KnowledgeSource source) =>
        CanSearch(library) && IsIndexed(source) && !source.SyncQueued && library.ReplacementSourceId != source.Id;

    internal static void ChangeBarrier(KnowledgeLibrary library, KnowledgeSource source, bool open)
    {
        if (source.VisitorEligible == open) return;
        // Rotate even on opening so a formerly blocked snapshot can never start
        // working for another agent. Sibling source versions and grants stay intact.
        source.ApprovalVersion = checked(source.ApprovalVersion + 1);
        source.VisitorEligible = open;
        library.SourceSetVersion = checked(library.SourceSetVersion + 1);
    }

    public static bool HasApproval(AgentKnowledgeLibrary link, KnowledgeSource source) =>
        link.AccountId == source.AccountId && link.LibraryId == source.LibraryId && source.VisitorEligible
        && KnowledgeSourceGrant.Read(link.VisitorSourceGrantsJson).Any(g => g.Covers(source));

    public static bool IsSearchableSource(KnowledgeLibrary library, KnowledgeSource source) => source.VisitorEligible
        && IsIndexed(source) && (library.State == "Ready" || source.Id != library.ReplacementSourceId);

    internal static Dictionary<Guid, KnowledgeRead> ReadSources(KnowledgeLibrary library, string? json)
    {
        if (!CanSearch(library)) return [];
        var grants = KnowledgeSourceGrant.Read(json).ToDictionary(grant => grant.SourceId);
        return library.Sources.Where(source => IsSearchableSource(library, source)
                && grants.TryGetValue(source.Id, out var grant) && grant.Covers(source))
            .ToDictionary(source => source.Id, source => new KnowledgeRead(library.Id, source.CompletedSyncRequestId,
                grants[source.Id].GrantId, source.Id, source.ApprovalVersion));
    }

    internal static async Task<HashSet<KnowledgeRead>> CurrentReadsAsync(BlabboDbContext db, Guid accountId, Guid agentId,
        Guid[] libraryIds, CancellationToken ct)
    {
        var libraries = SearchableLibraries(db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
            .Where(l => l.AccountId == accountId && libraryIds.Contains(l.Id)));
        var assigned = await (from library in libraries
            join link in db.AgentKnowledgeLibraries on new { library.AccountId, LibraryId = library.Id }
                equals new { link.AccountId, link.LibraryId }
            where link.AgentId == agentId && link.VisitorSourceGrantsJson != null
                && db.Agents.Any(agent => agent.AccountId == accountId && agent.Id == agentId && agent.HasPublished
                    && agent.DraftOfId == null && agent.DeletedUtc == null && agent.Status == "Enabled")
            select new { Library = library, link.VisitorSourceGrantsJson }).ToListAsync(ct);
        return assigned.SelectMany(a => ReadSources(a.Library, a.VisitorSourceGrantsJson).Values).ToHashSet();
    }
}
