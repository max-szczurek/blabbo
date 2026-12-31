using System.Data;
using System.Diagnostics;
using Amazon.Runtime;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Blabbo.Core.Knowledge;

public sealed class KnowledgeInputException(string message) : Exception(message)
{
    internal string? SearchIssue { get; init; }
    internal bool ReservationConflict { get; init; }
}

public sealed partial class KnowledgeLibraries(BlabboDbContext db, KnowledgeOptions options,
    IKnowledgeProvider provider, KnowledgeAssignments assignments, TimeProvider time, ILogger<KnowledgeLibraries> log,
    IKnowledgeDocumentStore? documents = null, KnowledgePublicSources? publicSources = null)
{
    private const int MaxLibrariesPerAccount = 3;
    private const int MaxLibraries = 20;
    private const int MaxSourcesPerLibrary = 5;
    private const int SearchesPerLibraryPerDay = 100;

    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private IQueryable<KnowledgeLibrary> Owned(Guid accountId) =>
        db.KnowledgeLibraries.Where(x => x.AccountId == accountId);

    private void RequirePilot(Guid accountId)
    {
        if (!options.Allows(accountId)) throw new KeyNotFoundException();
    }

    public async Task<IReadOnlyList<KnowledgeLibrary>> ListAsync(Guid accountId, CancellationToken ct)
    {
        RequirePilot(accountId);
        return await Owned(accountId).AsNoTracking().Include(x => x.Sources).OrderBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<Guid> CreateAsync(Guid accountId, string? name, string? url, int depth, bool permission,
        CancellationToken ct, bool crawlHost = false, Guid? newId = null)
    {
        RequirePilot(accountId);
        var source = await WebsiteSourceAsync(url, depth, permission, crawlHost, ct);
        return await CreateLibraryAsync(accountId, name, source, ct, newId);
    }

    public Task<Guid> CreateDocumentLibraryAsync(Guid accountId, string? name, CancellationToken ct, Guid? newId = null)
    {
        RequireUploadAccess(accountId);
        return CreateLibraryAsync(accountId, name, null, ct, newId);
    }

    private async Task<Guid> CreateLibraryAsync(Guid accountId, string? name, KnowledgeSource? source, CancellationToken ct, Guid? newId)
    {
        RequirePilot(accountId);
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 140 })
            throw new KnowledgeInputException("Enter a library name of up to 140 characters.");

        await using var transaction = db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        if (await db.KnowledgeLibraries.CountAsync(ct) >= MaxLibraries
            || await Owned(accountId).CountAsync(ct) >= MaxLibrariesPerAccount)
            throw new KnowledgeInputException("The early access library limit has been reached.");
        var library = new KnowledgeLibrary
        {
            Id = newId ?? Guid.CreateVersion7(), AccountId = accountId, Name = name, UsageDayUtc = Now.Date
        };
        if (source is not null)
        {
            // Keep the original connector name and idempotency tokens for the first website.
            source.Id = library.Id;
            library.Sources.Add(source);
        }
        db.KnowledgeLibraries.Add(library);
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return library.Id;
    }

    public async Task AddWebsiteAsync(Guid accountId, Guid libraryId, string? url, int depth,
        bool permission, CancellationToken ct, bool crawlHost = false, bool fromEditor = false)
    {
        RequirePilot(accountId);
        var source = await WebsiteSourceAsync(url, depth, permission, crawlHost, ct);
        source.SyncQueued = fromEditor;
        await AppendWebsiteAsync(accountId, libraryId, source, ct);
    }

    // An approved Help action queues one page in the same transaction as its audit record.
    public async Task QueueHelpPageAsync(Guid accountId, Guid? libraryId, string name, string url, CancellationToken ct)
    {
        RequirePilot(accountId);
        var source = await WebsiteSourceAsync(url, 0, true, false, ct);
        source.SyncQueued = true;
        if (libraryId is Guid id) await AppendWebsiteAsync(accountId, id, source, ct);
        else await CreateLibraryAsync(accountId, name, source, ct, null);
    }

    private async Task AppendWebsiteAsync(Guid accountId, Guid libraryId, KnowledgeSource source, CancellationToken ct)
    {
        var library = await Owned(accountId).Include(x => x.Sources).SingleOrDefaultAsync(x => x.Id == libraryId, ct)
            ?? throw new KeyNotFoundException();
        if (library.State is "Syncing" or "Deleting" || library.LeaseUntilUtc > Now)
            throw new KnowledgeInputException("Wait for the current library operation to finish.");
        if (library.Sources.Count >= MaxSourcesPerLibrary)
            throw new KnowledgeInputException("Early access supports up to five sources per library.");
        var seedPath = source.SeedUrl.TrimEnd('/');
        if (library.Sources.Any(x => x.Kind == KnowledgeSource.Website && x.SeedUrl.TrimEnd('/') == seedPath
            && x.CrawlDepth == source.CrawlDepth && x.CrawlHost == source.CrawlHost))
            throw new KnowledgeInputException("This website is already in the library.");

        library.Sources.Add(source);
        RecordSourceChange(library, source);
        library.State = "New";
        library.Failure = null;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new KnowledgeInputException("The library changed. Reload it before continuing.");
        }
    }

    private async Task<KnowledgeSource> WebsiteSourceAsync(string? url, int depth, bool permission, bool crawlHost,
        CancellationToken ct)
    {
        if (!permission) throw new KnowledgeInputException("Confirm that you have permission to index the website.");
        var seed = KnowledgeWebsite.Parse(url, options.AllowedHosts, options.AllowPublicWebsites)
            ?? throw new KnowledgeInputException(options.AllowPublicWebsites
                ? "Enter a public HTTPS page without a query or fragment."
                : "Enter an HTTPS page on an approved host without a query or fragment.");
        if (depth is < 0 or > 2 || (crawlHost && (depth == 0 || seed.AbsolutePath != "/")))
            throw new KnowledgeInputException("For a whole-site crawl, use the host’s home page and a crawl depth above zero.");
        if (options.AllowPublicWebsites) await PublicSources.VerifyHostAsync(seed, ct);
        return new() { SeedUrl = seed.AbsoluteUri, CrawlDepth = depth, CrawlHost = crawlHost, PermissionConfirmedUtc = Now };
    }

    public async Task RenameAsync(Guid accountId, Guid libraryId, string? name, CancellationToken ct)
    {
        RequirePilot(accountId);
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 140 })
            throw new KnowledgeInputException("Enter a library name of up to 140 characters.");
        var library = await EditableLibraryAsync(accountId, libraryId, ct);
        library.Name = name;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteSourceAsync(Guid accountId, Guid libraryId, Guid sourceId, CancellationToken ct)
    {
        RequirePilot(accountId);
        var library = await EditableLibraryAsync(accountId, libraryId, ct);
        var source = library.Sources.SingleOrDefault(s => s.Id == sourceId) ?? throw new KeyNotFoundException();
        if (source.Kind == KnowledgeSource.Document)
        {
            await DeleteDocumentAsync(accountId, libraryId, sourceId, ct);
            return;
        }
        // Stop retrieval before removing the website connector. Keep its ID on failure for retry.
        source.VisitorEligible = false;
        source.SyncQueued = false;
        source.SyncFailure = "Website removal pending. Retry removal.";
        RecordSourceChange(library, source);
        await BeginDocumentChangeAsync(library, ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            if (source.DataSourceId != null)
            {
                var state = await provider.SourceStateAsync(library, source, timeout.Token);
                if (state is not ("ABSENT" or "DELETING"))
                    await provider.DeleteSourceAsync(library, source, timeout.Token);
                while (state != "ABSENT")
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
                    state = await provider.SourceStateAsync(library, source, timeout.Token);
                }
            }
            RemoveSource(library, source);
        }
        catch (Exception ex) when (IsStorageFailure(ex, ct))
        {
            throw new KnowledgeInputException("Website removal did not finish. Retry removal.");
        }
        finally
        {
            library.LeaseUntilUtc = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    public async Task SetAssignmentAsync(Guid accountId, Guid libraryId, Guid agentId, bool attached, CancellationToken ct)
    {
        RequirePilot(accountId);
        if (!await Owned(accountId).AnyAsync(l => l.Id == libraryId && l.State != "Deleting", ct))
            throw new KeyNotFoundException();
        var working = await assignments.WorkingAsync(accountId, agentId, ct) ?? throw new KeyNotFoundException();
        var current = await assignments.LoadAsync(working, ct);
        var ids = attached ? current.Libraries.Append(libraryId) : current.Libraries.Where(id => id != libraryId);
        var selected = ids.Distinct().ToArray();
        var eligible = await db.KnowledgeSources.Where(s => s.AccountId == accountId && selected.Contains(s.LibraryId)
            && s.VisitorEligible).Select(s => s.Id).ToListAsync(ct);
        var errors = await assignments.SaveAsync(accountId, agentId, working.ConcurrencyStamp, selected,
            current.Required && selected.Length != 0, ct, current.VisitorSources?.Where(approval => eligible.Contains(approval.SourceId)));
        if (errors.Count != 0) throw new KnowledgeInputException(string.Join(" ", errors));
    }

    public async Task SetSourceVisibilityAsync(Guid accountId, Guid libraryId, Guid sourceId, bool visitorEligible,
        CancellationToken ct, int? expectedVersion = null)
    {
        RequirePilot(accountId);
        // Withdrawal must remain possible while another file is being processed.
        // The library rowversion protects against overlapping worker writes.
        var library = visitorEligible ? await EditableLibraryAsync(accountId, libraryId, ct)
            : await Owned(accountId).Include(l => l.Sources)
                .SingleOrDefaultAsync(l => l.Id == libraryId && l.State != "Deleting", ct)
                ?? throw new KeyNotFoundException();
        var source = library.Sources.SingleOrDefault(s => s.Id == sourceId && s.DocumentState != "Removing")
            ?? throw new KeyNotFoundException();
        if (expectedVersion.HasValue && expectedVersion != source.ApprovalVersion)
            throw new KnowledgeInputException("The source changed. Review the current version before withdrawing access.");
        KnowledgeVisitorAccess.ChangeBarrier(library, source, visitorEligible);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new KnowledgeInputException("The library changed. Reload it before continuing.");
        }
    }

    // Retire the legacy library snapshot, but only rotate the changed source.
    // Never turn an unverified full-library failure into a searchable library.
    private static void RecordSourceChange(KnowledgeLibrary library, KnowledgeSource source)
    {
        library.SourceSetVersion = checked(library.SourceSetVersion + 1);
        source.ApprovalVersion = checked(source.ApprovalVersion + 1);
        if (library.State == "Ready" || library.ReplacementSourceId != null && library.State != "Syncing")
            library.ReplacementSourceId = source.Id;
    }

    public Task AdvanceAsync(Guid accountId, Guid libraryId, bool synchronize, bool delete, CancellationToken ct,
        Guid? sourceId = null) => AdvanceAsync(accountId, libraryId, synchronize, delete, automatic: false, ct, sourceId);

    public Task AdvancePendingSyncAsync(Guid accountId, Guid libraryId, CancellationToken ct) =>
        AdvanceAsync(accountId, libraryId, synchronize: false, delete: false, automatic: true, ct);

    private async Task AdvanceAsync(Guid accountId, Guid libraryId, bool synchronize, bool delete,
        bool automatic, CancellationToken ct, Guid? sourceId = null)
    {
        RequirePilot(accountId);
        var library = await Owned(accountId).Include(x => x.Sources).SingleOrDefaultAsync(x => x.Id == libraryId, ct)
            ?? throw new KeyNotFoundException();
        var now = Now;
        if (automatic)
        {
            if (library.LeaseUntilUtc > now || library.NextSyncCheckUtc > now) return;
            if (library.State is not ("Syncing" or "Deleting"))
            {
                var queued = library.Sources.Where(s => s.SyncQueued && (s.Kind == KnowledgeSource.Website || s.DocumentState is "Stored" or "Removing"))
                    .OrderBy(s => s.PermissionConfirmedUtc).ThenBy(s => s.Id).FirstOrDefault();
                if (queued is null) return;
                BeginSync(library, queued.Id, [queued], now);
            }
        }
        if (library.LeaseUntilUtc > now) throw new KnowledgeInputException("An operation is in progress. Check again shortly.");
        if (delete) library.State = "Deleting";
        if (!delete && synchronize && library.State is "New" or "Ready" or "Failed")
        {
            sourceId ??= library.ReplacementSourceId;
            var sources = library.Sources.Where(s => sourceId is null || s.Id == sourceId).ToArray();
            if (sourceId is not null && sources.Length == 0) throw new KeyNotFoundException();
            if (sources.Any(source => source.DocumentState == "Uploading"))
                throw new KnowledgeInputException("Finish uploading or remove the incomplete document before processing.");
            if (sources.Any(source => source.LastSyncAttemptUtc > Now.AddMinutes(-5)))
                throw new KnowledgeInputException("Wait five minutes between update attempts for the same source.");
            BeginSync(library, sourceId, sources, now);
        }
        if (library.State is not ("Syncing" or "Deleting")) return;
        library.LeaseUntilUtc = Now.AddMinutes(2);
        library.Failure = null;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new KnowledgeInputException("The library changed. Reload it before continuing.");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            if (library.State == "Deleting")
                await DeleteAsync(library, timeout.Token);
            else
                await SynchronizeAsync(library, timeout.Token);
        }
        catch (KnowledgeInputException ex)
        {
            if (library.State == "Deleting") library.Failure = ex.Message;
            else if (library.Sources.SingleOrDefault(s => s.Id == library.SyncSourceId) is { } source)
                FailSource(library, source, ex.Message);
            else Fail(library, ex.Message);
        }
        catch (AmazonServiceException ex)
        {
            log.LogWarning("Knowledge operation failed with AWS error {Code} and request {RequestId}", ex.ErrorCode, ex.RequestId);
            library.Failure = library.State == "Syncing" ? "Bedrock could not complete this step. Processing will retry automatically."
                : "Bedrock could not complete this step. Check progress to retry.";
        }
        catch (AmazonClientException)
        {
            log.LogWarning("The Bedrock client could not complete a knowledge operation.");
            library.Failure = library.State == "Syncing" ? "Bedrock is unavailable. Processing will retry automatically."
                : "Bedrock is unavailable. Check progress to retry.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            library.Failure = library.State == "Syncing" ? "Bedrock timed out. Processing will retry automatically."
                : "Bedrock timed out. Check progress to continue.";
        }
        finally
        {
            library.LeaseUntilUtc = null;
            library.NextSyncCheckUtc = library.State is "Syncing" or "Deleting"
                ? Now.AddSeconds(library.Failure is null ? 8 : 45) : null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static void BeginSync(KnowledgeLibrary library, Guid? sourceId, IEnumerable<KnowledgeSource> sources, DateTime now)
    {
        var isolated = library.State == "Ready" || library.ReplacementSourceId != null;
        library.ReplacementSourceId = isolated ? sourceId : null;
        library.SyncRequestId = Guid.NewGuid();
        library.SyncSourceId = sourceId;
        foreach (var source in sources)
        {
            // A crawl can replace content at the same URL and provider ID.
            // Invalidate before contacting Bedrock, even if ingestion later fails.
            if (source.Kind == KnowledgeSource.Website && source.LastSuccessfulSyncUtc != null)
            {
                source.ApprovalVersion = checked(source.ApprovalVersion + 1);
                library.SourceSetVersion = checked(library.SourceSetVersion + 1);
            }
            source.SyncQueued = false;
            source.IngestionJobId = null;
            source.LastSyncAttemptUtc = now;
            source.SyncFailure = null;
        }
        library.LastSyncAttemptUtc = now;
        library.State = "Syncing";
    }

    private async Task DeleteAsync(KnowledgeLibrary library, CancellationToken ct)
    {
        foreach (var source in library.Sources.Where(x => x.Kind == KnowledgeSource.Document))
            await RemoveObjectsAsync(source, ct);
        if (library.SyncRequestId is not null)
            library.KnowledgeBaseId ??= await provider.FindLibraryAsync(library, ct);
        if (library.KnowledgeBaseId is { } id && await provider.LibraryStateAsync(id, ct) is { } state)
        {
            if (state != "DELETING") await provider.DeleteAsync(id, ct);
            return;
        }
        db.KnowledgeLibraries.Remove(library);
    }

    private async Task SynchronizeAsync(KnowledgeLibrary library, CancellationToken ct)
    {
        if (library.Sources.Count == 0)
        {
            library.State = "New";
            return;
        }
        if (library.KnowledgeBaseId is null)
        {
            library.KnowledgeBaseId = await provider.CreateLibraryAsync(library, ct);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        switch (await provider.LibraryStateAsync(library.KnowledgeBaseId, ct))
        {
            case "CREATING": return;
            case "ACTIVE": break;
            default: Fail(library, "Bedrock could not prepare the library. Delete it and create a new one if retry fails."); return;
        }
        foreach (var source in library.Sources.Where(s => library.SyncSourceId is null || s.Id == library.SyncSourceId)
            .OrderBy(s => s.Id).ToList())
        {
            if (source.DocumentState == "Removing")
            {
                if (!await SynchronizeRemovalAsync(library, source, ct)) return;
                continue;
            }
            if (source.CompletedSyncRequestId == library.SyncRequestId) continue;
            if (!await SynchronizeSourceAsync(library, source, ct)) return;
        }
        FinishOperation(library);
    }

    private void FinishOperation(KnowledgeLibrary library)
    {
        var failed = library.Sources.FirstOrDefault(s => s.SyncFailure != null);
        if (failed is not null)
            Fail(library, failed.SyncFailure!);
        else if (library.Sources.Count > 0 && library.Sources.All(s => s.LastSuccessfulSyncUtc != null
            && !s.SyncQueued && (s.DocumentState is null or "Stored")))
        {
            library.LastSuccessfulSyncUtc = Now;
            library.State = "Ready";
            library.ReplacementSourceId = null;
        }
        else library.State = "New";

        if (library.ReplacementSourceId != null && library.State != "Ready")
            library.ReplacementSourceId = library.Sources.FirstOrDefault(s =>
                s.SyncQueued || !KnowledgeVisitorAccess.IsIndexed(s))?.Id;
    }

    private async Task<bool> SynchronizeSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        if (source.Kind == KnowledgeSource.Website && source.IngestionJobId is null && options.AllowPublicWebsites)
        {
            try { await PublicSources.VerifyHostAsync(new Uri(source.SeedUrl), ct); }
            catch (KnowledgeInputException ex)
            {
                FailSource(library, source, ex.Message);
                return false;
            }
        }
        if (source.DataSourceId is null)
        {
            source.DataSourceId = await provider.CreateSourceAsync(library, source, ct);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        var state = await provider.SourceStateAsync(library, source, ct);
        if (state == "CREATING") return false;
        if (state != "AVAILABLE")
        {
            FailSource(library, source, source.Kind == KnowledgeSource.Document
                ? "Bedrock could not prepare a document source."
                : "Bedrock could not prepare this website source.");
            return false;
        }
        if (source.IngestionJobId is null)
        {
            source.IngestionJobId = await provider.StartAsync(library, source, ct);
            return false;
        }
        var sync = await provider.SyncStateAsync(library, source, ct);
        if (sync.State is "STARTING" or "IN_PROGRESS" or "STOPPING") return false;
        if (sync.State != "COMPLETE" || sync.Failed > 0)
        {
            FailSource(library, source, source.Kind == KnowledgeSource.Document
                ? "Bedrock could not index a document. Check the file or replace it and try again."
                : "The website update failed. Check its crawler rules.");
            return false;
        }
        // A stopped job may already have indexed the current replacement, leaving nothing new for the retry.
        if (source.LastSuccessfulSyncUtc is null && sync.Indexed == 0
            && !(source.Kind == KnowledgeSource.Document && library.ReplacementSourceId == source.Id && await provider.HasIndexedDocumentAsync(library, source, ct)))
        {
            FailSource(library, source, source.Kind == KnowledgeSource.Document
                ? "Bedrock indexed no text from a document. Check the file and try again."
                : "No pages were indexed. Check that the URL is public and crawlable.");
            return false;
        }
        source.LastSuccessfulSyncUtc = Now;
        source.CompletedSyncRequestId = library.SyncRequestId;
        return true;
    }

    private static void FailSource(KnowledgeLibrary library, KnowledgeSource source, string message)
    {
        source.SyncFailure = message;
        Fail(library, message);
    }

    private static void Fail(KnowledgeLibrary library, string message)
    {
        library.State = "Failed";
        library.Failure = message;
    }

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(Guid accountId, Guid libraryId, Guid agentId, string? query, CancellationToken ct)
    {
        RequirePilot(accountId);
        var working = await assignments.WorkingAsync(accountId, agentId, ct) ?? throw new KeyNotFoundException();
        return await SearchRevisionAsync(accountId, libraryId, agentId, working.Id, query, ct);
    }

    internal async Task<IReadOnlyList<KnowledgeHit>> SearchRevisionAsync(
        Guid accountId, Guid libraryId, Guid agentId, Guid revisionId, string? query, CancellationToken ct, bool forVisitors = false)
    {
        RequirePilot(accountId);
        query = query?.Trim();
        if (query is not { Length: > 0 and <= 500 }) throw new KnowledgeInputException("Enter a question of up to 500 characters.");

        var assigned = Owned(accountId).Where(x => x.Id == libraryId
            && db.AgentKnowledgeLibraries.Any(a => a.AccountId == accountId && a.AgentId == revisionId && a.LibraryId == x.Id
                && (!forVisitors || a.VisitorSourceGrantsJson != null))
            && db.Agents.Any(a => a.AccountId == accountId && a.Id == revisionId && a.DeletedUtc == null
                && (forVisitors ? a.DraftOfId == null && a.Id == agentId && a.HasPublished && a.Status == "Enabled"
                    : a.DraftOfId == agentId || a.DraftOfId == null && a.Id == agentId)));
        var available = forVisitors ? KnowledgeVisitorAccess.SearchableLibraries(assigned)
            : assigned.Where(x => x.State == "Ready" && x.KnowledgeBaseId != null);
        var library = await available.AsNoTracking().Include(x => x.Sources).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        Dictionary<Guid, KnowledgeRead> reads = [];
        if (forVisitors)
        {
            var json = await db.AgentKnowledgeLibraries.AsNoTracking()
                .Where(a => a.AccountId == accountId && a.AgentId == revisionId && a.LibraryId == library.Id)
                .Select(a => a.VisitorSourceGrantsJson).SingleOrDefaultAsync(ct);
            reads = KnowledgeVisitorAccess.ReadSources(library, json);
            if (reads.Count == 0) throw new KeyNotFoundException();
            library.Sources = library.Sources.Where(source => reads.ContainsKey(source.Id)).ToList();
        }

        var day = Now.Date;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Keep the library alive for the reservation without changing its operation rowversion.
            if (!await db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM dbo.KnowledgeLibrary WITH (UPDLOCK, HOLDLOCK)
                WHERE AccountId = {accountId} AND Id = {libraryId}
                """).AnyAsync(ct) || !await available.AnyAsync(x => forVisitors || x.SyncRequestId == library.SyncRequestId, ct))
                throw new KeyNotFoundException();

            // This ledger survives library removal, so creating new libraries cannot reset the deployment budget.
            var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.KnowledgeRetrievalDaily WITH (UPDLOCK, HOLDLOCK)
                    SET Requests = Requests + 1 WHERE DayUtc = {day} AND Requests < {options.MaxDailyRetrievals};
                IF @@ROWCOUNT = 0 AND NOT EXISTS
                    (SELECT 1 FROM dbo.KnowledgeRetrievalDaily WITH (UPDLOCK, HOLDLOCK) WHERE DayUtc = {day})
                    INSERT dbo.KnowledgeRetrievalDaily (DayUtc, Requests) VALUES ({day}, 1);
                """, ct);
            if (reserved != 1) throw new KnowledgeInputException("Knowledge search has reached the deployment's daily limit.") { SearchIssue = "deployment_limit" };
            var spent = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.KnowledgeLibraryUsage WITH (UPDLOCK, HOLDLOCK)
                    SET Requests = CASE WHEN DayUtc = {day} THEN Requests + 1 ELSE 1 END, DayUtc = {day}
                    WHERE AccountId = {accountId} AND LibraryId = {libraryId}
                        AND (DayUtc < {day} OR DayUtc = {day} AND Requests < {SearchesPerLibraryPerDay});
                IF @@ROWCOUNT = 0 AND NOT EXISTS (
                    SELECT 1 FROM dbo.KnowledgeLibraryUsage WITH (UPDLOCK, HOLDLOCK)
                    WHERE AccountId = {accountId} AND LibraryId = {libraryId})
                    INSERT dbo.KnowledgeLibraryUsage (AccountId, LibraryId, DayUtc, Requests) VALUES ({accountId}, {libraryId}, {day}, 1);
                """, ct);
            if (spent != 1) throw new KnowledgeInputException("The library reached its daily search limit.") { SearchIssue = "library_limit" };
            await transaction.CommitAsync(ct);
        }

        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<KnowledgeHit> hits;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { hits = await provider.SearchAsync(library, agentId, revisionId, query, timeout.Token, forVisitors: forVisitors); }
        catch (AmazonServiceException ex)
        {
            log.LogWarning("Knowledge retrieval failed with AWS error {Code} and request {RequestId}", ex.ErrorCode, ex.RequestId);
            throw new KnowledgeInputException("Bedrock could not search this library. Try again shortly.");
        }
        catch (UnauthorizedAccessException)
        {
            log.LogWarning("A Bedrock credential scope failed local validation.");
            throw new KnowledgeInputException("Bedrock is unavailable. Try again shortly.");
        }
        catch (AmazonClientException)
        {
            log.LogWarning("The Bedrock client could not complete a knowledge search.");
            throw new KnowledgeInputException("Bedrock is unavailable. Try again shortly.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new KnowledgeInputException("Bedrock search timed out. Try again shortly.");
        }
        if (!await available.AnyAsync(x => forVisitors || x.SyncRequestId == library.SyncRequestId, ct))
            throw new KeyNotFoundException();
        KnowledgeRead? Preview(KnowledgeSource source) => forVisitors ? null :
            new(library.Id, source.CompletedSyncRequestId, null, source.Id, source.ApprovalVersion);
        var verified = new List<KnowledgeHit>();
        foreach (var hit in hits)
        {
            var sources = !forVisitors && hit.SourceId == null ? library.Sources.AsEnumerable()
                : library.Sources.Where(s => s.Id == hit.SourceId);
            if (hit.DocumentId is { } id)
            {
                if (options.DocumentsConfigured && sources.FirstOrDefault(s => s.Id == id
                    && s.Kind == KnowledgeSource.Document && s.DocumentState == "Stored") is { } document)
                    verified.Add(hit with
                    {
                        SourceUrl = KnowledgeWebsite.ParsePublicUrl(document.PublicDocumentUrl)?.AbsoluteUri ?? "",
                        DocumentName = document.DocumentName, SourceId = document.Id,
                        PreviewSource = Preview(document), Read = reads.GetValueOrDefault(document.Id)
                    });
            }
            else if (sources.FirstOrDefault(source => KnowledgeWebsite.IsInScope(source, hit.SourceUrl)) is { } website)
                verified.Add(hit with { DocumentName = null, Read = reads.GetValueOrDefault(website.Id),
                    PreviewSource = hit.SourceId == website.Id ? Preview(website) : null });
        }
        log.LogInformation("Bedrock retrieval completed in {ElapsedMilliseconds} ms with {PassageCount} eligible passages.",
            Stopwatch.GetElapsedTime(started).TotalMilliseconds, verified.Count);
        return verified;
    }
}
