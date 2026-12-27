using System.Data;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blabbo.Core.Services;

/// <summary>Stores private settings and their assignments on a disabled agent row so preview
/// uses the same runtime, validation and tool checks as an embedded agent.</summary>
public sealed class AgentDraftService(BlabboDbContext db, IAgentService agents, TimeProvider time)
{
    public Task<Agent?> FindAsync(Guid accountId, Guid id, CancellationToken ct) =>
        DraftQuery(accountId, id).AsNoTracking().SingleOrDefaultAsync(ct);

    private IQueryable<Agent> DraftQuery(Guid accountId, Guid id) =>
        db.Agents.Include(a => a.Origins).Where(a => a.AccountId == accountId && a.DraftOfId == id && a.DeletedUtc == null);

    public async Task<AgentResult> CreateAsync(Guid accountId, AgentInput input, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(IsolationLevel.ReadCommitted, ct);
        input.Enabled = false;
        var result = await agents.CreateAsync(accountId, input, ct);
        if (!result.Success) return result;
        result.Agent!.HasPublished = false;
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return result;
    }

    public Task<AgentResult> SaveAsync(Guid accountId, Guid id, AgentInput input, CancellationToken ct, string? actor = null) =>
        RetryDeadlockAsync(() => SaveSettingsAsync(accountId, id, input, ct, actor), ct);

    private async Task<AgentResult> SaveSettingsAsync(Guid accountId, Guid id, AgentInput input, CancellationToken ct, string? actor)
    {
        if (AgentService.Validate(input, out _, out _) is { Count: > 0 } errors)
            return new AgentResult(false, errors, null);

        await using var transaction = await BeginAsync(IsolationLevel.ReadCommitted, ct);
        var root = await LockRootAsync(accountId, id, ct);
        if (root is null) return AgentResult.Fail("Agent not found.");
        var draft = await DraftQuery(accountId, id).SingleOrDefaultAsync(ct);
        if (!Current(draft ?? root, input.ConcurrencyStamp)) return Stale();

        var working = draft ?? (root.HasPublished ? await ForkAsync(root, ct) : root);
        input.Enabled = false;
        var previous = AppearanceSettings.FromJson(working.AppearanceJson);
        var requestedRevision = input.ConcurrencyStamp;
        AgentResult result;
        try
        {
            input.ConcurrencyStamp = working.ConcurrencyStamp;
            result = await agents.UpdateAsync(accountId, working.Id, input, ct);
        }
        finally
        {
            input.ConcurrencyStamp = requestedRevision;
        }
        if (!result.Success)
        {
            if (transaction != null) await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return result;
        }
        if (actor != null)
        {
            db.ManagementEvents.Add(new ManagementEvent
            {
                AccountId = accountId, ActorId = actor, ResourceId = id, CreatedUtc = time.GetUtcNow().UtcDateTime,
                Operation = previous == input.Appearance ? "draft.saved" : "draft.appearance.changed"
            });
            await db.SaveChangesAsync(ct);
        }
        if (transaction != null) await transaction.CommitAsync(ct);
        return result with { Agent = root, AppearanceChange = previous == input.Appearance
            ? null : new AppearanceDiff(previous, input.Appearance) };
    }

    public Task<IReadOnlyList<string>> SaveAssignmentsAsync(
        Guid accountId, Guid id, byte[]? revision,
        Func<Guid, Task<IReadOnlyList<string>>> save, CancellationToken ct,
        IsolationLevel isolation = IsolationLevel.ReadCommitted) =>
        RetryDeadlockAsync(() => SaveAssignmentsOnceAsync(accountId, id, revision, save, ct, isolation), ct);

    private async Task<IReadOnlyList<string>> SaveAssignmentsOnceAsync(
        Guid accountId, Guid id, byte[]? revision,
        Func<Guid, Task<IReadOnlyList<string>>> save, CancellationToken ct, IsolationLevel isolation)
    {
        await using var transaction = await BeginAsync(isolation, ct);
        var root = await LockRootAsync(accountId, id, ct);
        if (root is null) return ["Agent not found."];
        var draft = await DraftQuery(accountId, id).SingleOrDefaultAsync(ct);
        if (!Current(draft ?? root, revision)) return Stale().Errors;

        var working = draft ?? (root.HasPublished ? await ForkAsync(root, ct) : root);
        var errors = await save(working.Id);
        if (errors.Count > 0)
        {
            if (transaction != null) await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return errors;
        }
        working.UpdatedUtc = time.GetUtcNow().UtcDateTime;
        db.Entry(working).Property(a => a.UpdatedUtc).IsModified = true;
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return [];
    }

    public Task<AgentResult> PublishAsync(Guid accountId, Guid id, byte[]? revision, CancellationToken ct) =>
        RetryDeadlockAsync(() => PublishOnceAsync(accountId, id, revision, ct), ct);

    private async Task<AgentResult> PublishOnceAsync(Guid accountId, Guid id, byte[]? revision, CancellationToken ct)
    {
        // Prevent shared definitions from being removed while they are being validated and published.
        await using var transaction = await BeginAsync(IsolationLevel.Serializable, ct);
        var root = await LockRootAsync(accountId, id, ct);
        if (root is null) return AgentResult.Fail("Agent not found.");
        var draft = await DraftQuery(accountId, id).SingleOrDefaultAsync(ct);
        if (draft == null && root.HasPublished) return AgentResult.Fail("Save a draft before publishing.");
        var working = draft ?? root;
        if (!Current(working, revision)) return Stale();

        var approvals = await db.AgentKnowledgeLibraries.AsNoTracking()
            .Where(a => a.AccountId == accountId && a.AgentId == working.Id && a.VisitorGrantId != null).ToListAsync(ct);
        foreach (var approval in approvals)
        {
            var library = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                .SingleOrDefaultAsync(l => l.AccountId == accountId && l.Id == approval.LibraryId, ct);
            var grants = KnowledgeSourceGrant.Read(approval.VisitorSourceGrantsJson);
            if (library is null || grants.Length == 0 || grants.Any(grant => !library.Sources.Any(s => s.VisitorEligible && grant.Covers(s))))
                return AgentResult.Fail("A library's sources changed. Review and save visitor approval before publishing.");
            if (KnowledgeVisitorAccess.ReadSources(library, approval.VisitorSourceGrantsJson).Count != grants.Length)
                return AgentResult.Fail("Sync the sources approved for visitors before publishing.");
        }

        if (await AssignmentsUnavailableAsync(working, ct))
            return AgentResult.Fail("A selected skill, connection, tool or knowledge library is no longer available. Review the draft assignments.");

        var input = AgentService.ToInput(working);
        input.Enabled = root.Status == "Enabled";
        if (draft != null)
        {
            await ClearAssignmentsAsync(root.Id, ct);
            await CopyAssignmentsAsync(draft, root, ct);
            await db.SaveChangesAsync(ct);
        }

        // Copying revision-level settings can update the root row version within this transaction.
        input.ConcurrencyStamp = root.ConcurrencyStamp;
        var result = await agents.UpdateAsync(accountId, root.Id, input, ct);
        if (!result.Success)
        {
            if (transaction != null) await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return result;
        }

        root.HasPublished = true;
        root.KnowledgeEverPublished |= await db.AgentKnowledgeLibraries.AnyAsync(a =>
            a.AccountId == accountId && a.AgentId == root.Id && a.VisitorSourceGrantsJson != null, ct);
        if (draft != null)
        {
            await ClearAssignmentsAsync(draft.Id, ct);
            draft.DeletedUtc = time.GetUtcNow().UtcDateTime;
        }
        var allowed = root.Origins.Select(o => o.Origin).ToArray();
        var now = time.GetUtcNow().UtcDateTime;
        await db.VisitorSessions
            .Where(s => s.RevokedUtc == null && (s.AgentId == root.Id && s.Mode == "Public" && !allowed.Contains(s.HostOrigin)
                || draft != null && s.AgentId == working.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedUtc, now), ct);
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return result;
    }

    public Task<AgentResult> DiscardAsync(Guid accountId, Guid id, byte[]? revision, CancellationToken ct) =>
        RetryDeadlockAsync(async () =>
        {
            await using var transaction = await BeginAsync(IsolationLevel.ReadCommitted, ct);
            var root = await LockRootAsync(accountId, id, ct);
            if (root is null) return AgentResult.Fail("Agent not found.");
            var draft = await DraftQuery(accountId, id).SingleOrDefaultAsync(ct);
            if (draft is null) return AgentResult.Fail("There is no private draft to discard.");
            if (!Current(draft, revision)) return Stale();

            var now = time.GetUtcNow().UtcDateTime;
            await ClearAssignmentsAsync(draft.Id, ct);
            draft.DeletedUtc = now;
            await db.VisitorSessions.Where(s => s.AccountId == accountId && s.AgentId == draft.Id && s.RevokedUtc == null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedUtc, now), ct);
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return new AgentResult(true, [], root);
        }, ct);

    // Management writes own a serializable transaction spanning the precondition,
    // draft operation, activity record and retry receipt. Only the owner may commit or retry.
    private async Task<IDbContextTransaction?> BeginAsync(IsolationLevel isolation, CancellationToken ct) =>
        db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(isolation, ct) : null;

    private async Task<T> RetryDeadlockAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction != null) return await operation();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (attempt < 2 &&
                (ex is SqlException { Number: 1205 } || ex is DbUpdateException { InnerException: SqlException { Number: 1205 } }))
            {
                // SQL Server rolled back the whole transaction. Reload all entities before retrying.
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(50, 151) * (attempt + 1), ct);
            }
        }
    }

    private Task<Agent?> LockRootAsync(Guid accountId, Guid id, CancellationToken ct) =>
        (db.Database.IsSqlServer()
            ? db.Agents.FromSqlInterpolated($"SELECT * FROM dbo.Agent WITH (UPDLOCK, ROWLOCK) WHERE Id = {id} AND AccountId = {accountId} AND DraftOfId IS NULL AND DeletedUtc IS NULL")
            : db.Agents.Where(a => a.Id == id && a.AccountId == accountId && a.DraftOfId == null && a.DeletedUtc == null))
            .Include(a => a.Origins).SingleOrDefaultAsync(ct);

    private static bool Current(Agent agent, byte[]? revision) =>
        revision != null && agent.ConcurrencyStamp.AsSpan().SequenceEqual(revision);

    private static AgentResult Stale() => new(false, ["This draft changed elsewhere. Reload and try again."], null, Conflict: true);

    private async Task<Agent> ForkAsync(Agent root, CancellationToken ct)
    {
        var input = AgentService.ToInput(root);
        input.Enabled = false;
        var created = await agents.CreateAsync(root.AccountId, input, ct);
        var draft = created.Agent ?? throw new InvalidOperationException("Published settings failed draft validation.");
        draft.DraftOfId = root.Id;
        draft.HasPublished = false;
        draft.IdentityMode = root.IdentityMode;
        await CopyAssignmentsAsync(root, draft, ct);
        await db.SaveChangesAsync(ct);
        return draft;
    }

    private async Task<bool> AssignmentsUnavailableAsync(Agent agent, CancellationToken ct) =>
        await db.AgentSkills.AnyAsync(s => s.AgentId == agent.Id &&
            !db.SkillFiles.Any(f => f.Id == s.SkillFileId && f.AccountId == agent.AccountId && f.DeletedUtc == null), ct)
        || await db.AgentConnections.AnyAsync(a => a.AgentId == agent.Id &&
            !db.Connections.Any(c => c.Id == a.ConnectionId && c.AccountId == agent.AccountId && c.DeletedUtc == null), ct)
        || await db.AgentHttpTools.AnyAsync(a => a.AgentId == agent.Id &&
            !db.HttpTools.Any(t => t.Id == a.HttpToolId && t.AccountId == agent.AccountId && t.DeletedUtc == null &&
                db.Connections.Any(c => c.Id == t.ConnectionId && c.DeletedUtc == null)), ct)
        || await db.AgentKnowledgeLibraries.AnyAsync(a => a.AccountId == agent.AccountId && a.AgentId == agent.Id
            && !db.KnowledgeLibraries.Any(l => l.AccountId == agent.AccountId && l.Id == a.LibraryId && l.State != "Deleting"), ct);

    private async Task ClearAssignmentsAsync(Guid id, CancellationToken ct)
    {
        await db.AgentSkills.Where(s => s.AgentId == id).ExecuteDeleteAsync(ct);
        await db.AgentConnections.Where(c => c.AgentId == id).ExecuteDeleteAsync(ct);
        await db.AgentHttpTools.Where(t => t.AgentId == id).ExecuteDeleteAsync(ct);
        await db.AgentKnowledgeLibraries.Where(a => a.AgentId == id).ExecuteDeleteAsync(ct);
    }

    private async Task CopyAssignmentsAsync(Agent source, Agent destination, CancellationToken ct)
    {
        destination.KnowledgeRequired = source.KnowledgeRequired;
        var knowledge = await db.AgentKnowledgeLibraries.AsNoTracking()
            .Where(a => a.AccountId == source.AccountId && a.AgentId == source.Id).ToListAsync(ct);
        db.AgentKnowledgeLibraries.AddRange(knowledge.Select(a => new AgentKnowledgeLibrary
        {
            AccountId = destination.AccountId, AgentId = destination.Id, LibraryId = a.LibraryId,
            VisitorGrantId = a.VisitorGrantId, VisitorSourceSetVersion = a.VisitorSourceSetVersion,
            VisitorSourcesJson = a.VisitorSourcesJson, VisitorSourceGrantsJson = a.VisitorSourceGrantsJson
        }));

        var skills = await db.AgentSkills.AsNoTracking().Where(s => s.AgentId == source.Id).ToListAsync(ct);
        db.AgentSkills.AddRange(skills.Select(s => new AgentSkill
        {
            AccountId = destination.AccountId, AgentId = destination.Id, SkillFileId = s.SkillFileId, SortOrder = s.SortOrder
        }));
        var connections = await db.AgentConnections.AsNoTracking().Where(c => c.AgentId == source.Id).ToListAsync(ct);
        var connectionIds = connections.Select(c => c.Id).ToArray();
        var mcp = await db.AgentMcpTools.AsNoTracking().Where(t => connectionIds.Contains(t.AgentConnectionId)).ToListAsync(ct);
        foreach (var c in connections)
        {
            var link = new AgentConnection
            {
                AccountId = destination.AccountId, AgentId = destination.Id, ConnectionId = c.ConnectionId, Alias = c.Alias, Enabled = c.Enabled
            };
            db.AgentConnections.Add(link);
            db.AgentMcpTools.AddRange(mcp.Where(t => t.AgentConnectionId == c.Id).Select(t => new AgentMcpTool
            {
                AccountId = destination.AccountId, AgentConnectionId = link.Id, ToolName = t.ToolName,
                RequiresConfirmation = t.RequiresConfirmation, ApprovedSchemaHash = t.ApprovedSchemaHash
            }));
        }
        var http = await db.AgentHttpTools.AsNoTracking().Where(t => t.AgentId == source.Id).ToListAsync(ct);
        db.AgentHttpTools.AddRange(http.Select(t => new AgentHttpTool
        {
            AccountId = destination.AccountId, AgentId = destination.Id, HttpToolId = t.HttpToolId,
            Enabled = t.Enabled, RequiresConfirmation = t.RequiresConfirmation
        }));
    }
}
