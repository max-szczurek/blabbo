using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// Only owner-scoped names cross the model boundary. IDs, versions, grants and object
// keys are resolved and pinned by the server, never supplied by the model or browser.
internal sealed record KnowledgeProposal(string Action, string Name, string? Page,
    Guid? LibraryId, Guid? SourceId, string Snapshot)
{
    internal static JsonObject Tool() => JsonNode.Parse("""
        {
          "name":"propose_knowledge",
          "description":"Request ONE review. add_page indexes one exact HTTPS page from the current question into an existing library, or a new one with the requested name. assign adds one existing library to the draft. approve selects one indexed source for visitors on the assigned draft. No action publishes. Use exact library and source names from the catalog. Omit source for assign.",
          "input_schema":{"type":"object","additionalProperties":false,
            "properties":{"action":{"type":"string","enum":["add_page","assign","approve"]},
              "library":{"type":"string"},"source":{"type":"string"}},"required":["action","library"]}
        }
        """)!.AsObject();

    private static string Label(KnowledgeSource source) => source.Kind == KnowledgeSource.Website
        ? source.SeedUrl : source.DocumentName ?? "";

    private static string ModelLabel(KnowledgeSource source) => source.Kind == KnowledgeSource.Website
        ? new Uri(source.SeedUrl).IdnHost : Label(source);

    internal sealed record Catalog(KnowledgeLibrary[] Libraries, KnowledgeSelection Selection, HashSet<Guid> Reserved,
        KnowledgeSelection Published, bool Enabled, ILookup<Guid, string> Users)
    {
        public object ForModel() => Libraries.Where(l => !Reserved.Contains(l.Id)).Select(l => new
        {
            library = l.Name, processing = KnowledgeStatus.Library(l), assigned = Selection.Libraries.Contains(l.Id),
            publishedAssignment = Published.Libraries.Contains(l.Id),
            agentsUsingLibrary = Users[l.Id].Distinct().Order().Take(20),
            sources = l.Sources.Select(s => new
            {
                source = ModelLabel(s), s.Kind, indexed = KnowledgeVisitorAccess.IsIndexed(s),
                status = KnowledgeStatus.Describe(l, s, Selection, Published, Enabled)
            })
        });

        public string Stamp() => JsonSerializer.Serialize(new
        {
            libraries = Libraries.OrderBy(l => l.Id).Select(l => new
            {
                l.Id, l.Version, l.Name, l.State, l.SourceSetVersion, l.SyncRequestId,
                sources = l.Sources.OrderBy(s => s.Id).Select(s => new
                {
                    s.Id, s.ApprovalVersion, s.VisitorEligible, s.DocumentKey, s.CompletedSyncRequestId,
                    s.SyncQueued, s.SyncFailure, s.LastSuccessfulSyncUtc, s.DocumentState
                })
            }),
            assigned = Selection.Libraries.Order(), approvals = Selection.VisitorSources!.OrderBy(v => v.SourceId),
            Selection.Required, Selection.VisitorApprovalNeedsReview, reserved = Reserved.Order()
        });
    }

    internal static async Task<Catalog> LoadAsync(BlabboDbContext db, KnowledgeAssignments assignments,
        Agent working, IConfiguration config, CancellationToken ct)
    {
        var libraries = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
            .Where(l => l.AccountId == working.AccountId).ToArrayAsync(ct);
        var slots = (config["Blabbo:Help:ManualSlots"] ?? "").Split(',')
            .Select(s => Guid.TryParse(s.Split(':')[0], out var id) ? id : Guid.Empty).ToHashSet();
        var root = working.DraftOfId is Guid rootId
            ? await db.Agents.AsNoTracking().SingleAsync(a => a.AccountId == working.AccountId && a.Id == rootId
                && a.DraftOfId == null && a.DeletedUtc == null, ct) : working;
        var selection = await assignments.LoadAsync(working, ct);
        var published = !root.HasPublished ? new KnowledgeSelection([], false)
            : working.Id == root.Id ? selection : await assignments.LoadAsync(root, ct);
        var users = await (from link in db.AgentKnowledgeLibraries.AsNoTracking()
            join agent in db.Agents on link.AgentId equals agent.Id
            where link.AccountId == working.AccountId && agent.AccountId == working.AccountId && agent.DeletedUtc == null
            select new { link.LibraryId, agent.Name }).ToListAsync(ct);
        return new(libraries, selection,
            libraries.Where(l => l.Sources.Any(s => slots.Contains(s.Id))).Select(l => l.Id).ToHashSet(),
            published, root.Status == "Enabled", users.ToLookup(x => x.LibraryId, x => x.Name));
    }

    private static KnowledgeInputException Invalid() => new("Choose one unambiguous library and source by name. Check Knowledge for indexing status and existing approvals.");

    internal static DraftProposal Create(Agent root, Agent working, Catalog catalog, KnowledgeOptions options,
        JsonObject call, string question, DateTimeOffset now)
    {
        if (call["input"] is not JsonObject args || args.Any(p => p.Key is not ("action" or "library" or "source")
            || p.Value?.GetValueKind() != JsonValueKind.String)) throw Invalid();
        var name = args["library"]?.ToString().Trim();
        var action = args["action"]?.ToString();
        var value = args["source"]?.ToString();
        if (name is not { Length: > 0 and <= 140 } || name.Any(c => char.IsControl(c)
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) throw Invalid();
        var matches = catalog.Libraries.Where(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var library = matches.FirstOrDefault();
        if (matches.Length > 1 || library != null && (catalog.Reserved.Contains(library.Id) ||
            library.State == "Deleting" || library.LeaseUntilUtc > now.UtcDateTime)) throw Invalid();
        name = library?.Name ?? name;
        var selected = catalog.Selection;
        var rows = new List<DraftProposal.Change>();
        KnowledgeSource? source = null;
        string? page = null;
        switch (action)
        {
            case "add_page":
                if (library == null && (catalog.Libraries.Length >= 3 || !question.Contains(name, StringComparison.OrdinalIgnoreCase)))
                    throw new KnowledgeInputException("Name a new library in your question or choose an existing one. Early access supports three libraries.");
                if (library != null && (library.State == "Syncing" || library.Sources.Count >= 5
                    || library.Sources.Any(s => s.SyncQueued || s.DocumentState is "Uploading" or "Removing"))) throw Invalid();
                var uri = KnowledgeWebsite.Parse(value, options.AllowedHosts, options.AllowPublicWebsites);
                if (uri == null || !question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Any(word => word.TrimEnd('.', ',') == value || word == value))
                    throw new KnowledgeInputException("Include the exact public HTTPS page in this question, without a query or fragment.");
                page = uri.AbsoluteUri;
                if (library?.Sources.Any(s => s.Kind == KnowledgeSource.Website && s.CrawlDepth == 0 &&
                    s.SeedUrl.TrimEnd('/') == page.TrimEnd('/')) == true)
                    throw new KnowledgeInputException("That page is already in this library.");
                rows.Add(new("Library", library == null ? "New library" : "Existing library", name));
                rows.Add(new("Index one public page", "Absent", page));
                rows.Add(new("Access", "None", "Preview only. No assignment or visitor approval."));
                break;
            case "assign":
                if (library == null || !string.IsNullOrEmpty(value) || selected.Libraries.Contains(library.Id)
                    || selected.Libraries.Count >= 3 || selected.VisitorApprovalNeedsReview) throw Invalid();
                rows.Add(new("Library", "Unassigned", name));
                rows.Add(new("Private preview", "No access", "All indexed sources in this library, including future updates. No new visitor approvals."));
                break;
            case "approve":
                if (library == null || !selected.Libraries.Contains(library.Id)
                    || selected.VisitorApprovalNeedsReview || string.IsNullOrWhiteSpace(value)) throw Invalid();
                var sources = library.Sources.Where(s => ModelLabel(s) == value || Label(s) == value).ToArray();
                if (sources.Length != 1 || !KnowledgeVisitorAccess.CanApprove(library, sources[0])
                    || selected.VisitorSources!.Any(v => v.SourceId == sources[0].Id)) throw Invalid();
                source = sources[0];
                rows.Add(new("Library", "Assigned", name));
                rows.Add(new("Source", "Private in draft", Label(source)));
                rows.Add(new("Reviewed version", "Current copy", source.ApprovalVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                rows.Add(new("Indexed copy", source.Kind,
                    source.LastSuccessfulSyncUtc!.Value.ToString("u", System.Globalization.CultureInfo.InvariantCulture)));
                if (source.Kind == KnowledgeSource.Website)
                    rows.Add(new("Website scope", "Private", source.CrawlDepth == 0 ? "Single page" :
                        $"{(source.CrawlHost ? "Whole host" : "Path")} to depth {source.CrawlDepth}"));
                var status = KnowledgeStatus.Describe(library, source, selected, catalog.Published, catalog.Enabled);
                rows.Add(new("Draft approval", "Private", "Approved for this agent’s draft only. Other sources unchanged."));
                rows.Add(new("Visitor access", status.VisitorAccess, "Unchanged. Publish separately to apply the draft."));
                break;
            default: throw Invalid();
        }
        var operation = new KnowledgeProposal(action, name, page, library?.Id, source?.Id, catalog.Stamp());
        return new(root.AccountId, AgentDetail.VersionTag(working, root), JsonSerializer.SerializeToElement(new { }),
            new(Guid.NewGuid(), root.Id, root.Name, now.AddMinutes(10), rows.ToArray(), action), operation);
    }

    internal async Task ApplyAsync(BlabboDbContext db, Agent working, Guid rootId, IServiceProvider services, CancellationToken ct)
    {
        var owner = working.AccountId;
        var assignments = services.GetRequiredService<KnowledgeAssignments>();
        var libraries = services.GetRequiredService<KnowledgeLibraries>();
        if (!services.GetRequiredService<KnowledgeOptions>().Allows(owner)) throw Invalid();
        var catalog = await LoadAsync(db, assignments, working, services.GetRequiredService<IConfiguration>(), ct);
        if (Snapshot != catalog.Stamp()) throw new DbUpdateConcurrencyException();
        var selected = catalog.Selection;
        var library = catalog.Libraries.SingleOrDefault(l => l.Id == LibraryId);
        IReadOnlyList<string> errors;
        var ids = selected.Libraries.ToList();
        // Existing library mutations invalidate sibling approvals. Never silently disturb
        // another draft or published agent while performing a one-source review.
        async Task GuardGrants()
        {
            if (library != null && await db.AgentKnowledgeLibraries.AnyAsync(x => x.AccountId == owner &&
                x.LibraryId == library.Id && (x.VisitorGrantId != null || x.VisitorSourceGrantsJson != null), ct))
                throw new KnowledgeInputException("This library has existing approvals. Use Knowledge to review the impact first.");
        }
        if (Action == "add_page")
        {
            await GuardGrants();
            await libraries.QueueHelpPageAsync(owner, LibraryId, Name, Page!, ct);
            return;
        }
        if (library == null) throw Invalid();
        if (Action == "assign")
        {
            ids.Add(library.Id);
            errors = await assignments.SaveAsync(owner, rootId, working.ConcurrencyStamp, ids, selected.Required, ct, selected.VisitorSources);
        }
        else if (Action == "approve")
        {
            var source = library.Sources.Single(s => s.Id == SourceId);
            errors = await assignments.SaveApprovalAsync(working, rootId, selected, new(source.Id, source.ApprovalVersion), true, ct);
        }
        else throw Invalid();
        if (errors.Count != 0) throw Invalid();
    }
}
