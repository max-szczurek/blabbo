using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record KnowledgeRead(Guid LibraryId, Guid? SyncRequestId, Guid? VisitorGrantId,
    Guid? SourceId = null, int? SourceVersion = null);
public sealed record HostedKnowledgeAccess(Guid User, Guid Workspace, Guid? IntegrationId, Guid? KeyId, string HistoryMode, DateTime? UpdatedUtc = null);

// These values are supplied by authenticated server entry points, never bound from a request body.
public sealed record KnowledgeTurn(Agent Agent, string Text, VisitorSession? Session = null, Conversation? Conversation = null,
    string? PreviewOwner = null, HostedKnowledgeAccess? Hosted = null, IReadOnlyList<ExecutionMessage>? HostMessages = null,
    Guid? ThreadId = null, string? Continuation = null)
{
    internal KnowledgeReplay? Replay { get; init; }
    internal bool UseHistory => !IsPreview || Replay != null;
    internal ResponseTrace? Trace { get; init; }
    public bool IsPreview => Session?.Mode == "Preview";
}

public sealed record KnowledgeEvidence(bool Engaged, bool Unavailable, IReadOnlyList<KnowledgeHit> Passages, IReadOnlyList<KnowledgeRead> Reads,
    string? Reference = null, bool Clarify = false)
{
    internal Exchange[] History { get; init; } = [];
}

/// <summary>Resolves the authorized revision and its bindings before accessing any provider.</summary>
public sealed class KnowledgeRetrieval
{
    internal delegate Task<IReadOnlyList<KnowledgeHit>> Search(Guid account, Guid library, Guid agent, Guid revision,
        string query, CancellationToken ct, bool forVisitors);

    private readonly BlabboDbContext db;
    private readonly KnowledgeOptions options;
    private readonly TimeProvider time;
    private readonly Search search;

    public KnowledgeRetrieval(BlabboDbContext db, KnowledgeOptions options, KnowledgeLibraries libraries, TimeProvider time,
        IDataProtectionProvider protection) : this(db, options, time, protection,
            (account, library, agent, revision, query, ct, visitors) =>
                libraries.SearchRevisionAsync(account, library, agent, revision, query, ct, visitors)) { }

    internal KnowledgeRetrieval(BlabboDbContext db, KnowledgeOptions options, TimeProvider time,
        IDataProtectionProvider protection, Search search)
    {
        this.db = db;
        this.options = options;
        this.time = time;
        this.search = search;
        References = new(protection, time);
        HostHistory = new(protection, time);
    }

    internal AnswerReferences References { get; }

    internal HostedWindow HostHistory { get; }

    internal async Task<Exchange[]> HistoryAsync(KnowledgeTurn turn, CancellationToken ct)
    {
        var history = turn.Conversation != null
            ? await ConversationWindow.ManagedAsync(db, turn, ct) : HostHistory.Open(turn);
        if (history.Length == 0 && turn.Conversation == null && turn.Continuation == null)
            return ConversationWindow.Questions(turn);
        var ids = history.SelectMany(x => x.Reads ?? []).Select(r => r.LibraryId).Distinct().ToArray();
        if (ids.Length == 0) return history;
        var current = await KnowledgeVisitorAccess.CurrentReadsAsync(db, turn.Agent.AccountId, turn.Agent.Id, ids, ct);
        return history.Select(x => x.Reads == null || x.Reads.Length > 0 && x.Reads.All(current.Contains)
            ? x : new Exchange(x.Question, "", []) { TurnId = x.TurnId, Clipped = x.Clipped }).ToArray();
    }

    private const int PassageLimit = 5;
    private const int CharacterBudget = 6_000;

    public Task<KnowledgeEvidence> RetrieveAsync(KnowledgeTurn request, CancellationToken ct,
        Func<string[], string?, Task<string?>>? resolve = null) =>
        RetrieveWithHistoryAsync(request, ct, resolve == null ? null :
            async (items, label) => await resolve(items.Select(x => x.Question).ToArray(), label) is { } query
                ? new KnowledgeFollowups.Resolution(query) : null);

    internal async Task<KnowledgeEvidence> RetrieveWithHistoryAsync(KnowledgeTurn request, CancellationToken ct,
        Func<Exchange[], string?, Task<KnowledgeFollowups.Resolution?>>? resolve)
    {
        var required = request.Agent.KnowledgeRequired;
        if (request.IsPreview ? request.PreviewOwner is null : !request.Agent.KnowledgeEverPublished)
            return new(false, false, [], []);
        if (!options.Allows(request.Agent.AccountId))
            return new(required, required, [], []);

        if (!await IsCurrentAsync(request, [], ct)) return new(true, true, [], []);
        var assigned = await Bindings(request).OrderBy(x => x.Library.Id).Take(3).ToListAsync(ct);
        if (assigned.Count == 0) return new(required, required && !request.IsPreview, [], []);

        var query = request.Text.Trim();
        if (query.Length == 0) return new(true, false, [], []);
        var expanded = request.UseHistory && options.ConversationMemory;
        var detail = request.Trace?.CaptureDetails != true ? null : request.Trace.Inspection = new KnowledgeInspection
        {
            Budget = expanded ? KnowledgeExcerpt.EvidenceBudget : CharacterBudget,
            Route = request.Replay != null ? "Owner replay" : request.IsPreview ? "Draft preview · standalone question" : "Visitor question"
        };
        if (request.Replay is { } replay && !await IsCurrentAsync(request, replay.Reads, ct))
            return new(true, true, [], []);
        var history = !expanded ? [] : request.Replay is { } run
            ? ConversationWindow.Bound(run.History) : await HistoryAsync(request, ct);
        detail?.Context(history, [], false, false);
        var position = expanded ? AnswerReferences.Position(query) : null;
        string? reference = null;
        string? selected = null;
        KnowledgeRead[] dependencies = [];
        if (position is { } index)
        {
            var list = history.LastOrDefault(x => x.Reference != null || AnswerReferences.Labels(x.Answer).Length > 0);
            // A list generated by an ordinary tool turn belongs to the ordinary path.
            if (list is { Reads: null } && !required) return new(false, false, [], []);
            reference = list?.Reference ?? request.Continuation;
            var state = References.Open(request, reference);
            if (state == null || index == 0 || index > state.Labels.Length ||
                !await IsCurrentAsync(request, state.Reads, ct))
                return new(true, false, [], [], Clarify: true);
            dependencies = state.Reads;
            selected = index == -1 ? state.Labels[^1] : state.Labels[index - 1];
        }
        // Explicit list references have authenticated labels. Otherwise let the resolver
        // interpret every subsequent turn, including fragments and language changes.
        if (selected != null || resolve == null)
            history = history.Select(x => x.ForTools()).ToArray();
        dependencies = dependencies.Concat(history.SelectMany(x => x.Reads ?? [])).Distinct().ToArray();
        if (resolve != null && expanded && (selected != null || history.Length > 0 || query.Length > 500))
        {
            var prior = history;
            detail?.Context(prior, [], selected == null, false);
            var resolved = await resolve(history, selected);
            if (resolved == null) return new(true, false, [], []);
            query = resolved.Query;
            if (resolved.Standalone)
            {
                history = history.Select(x => x.ForTools()).ToArray();
                dependencies = [];
            }
            else if (resolved.Transform)
            {
                // Never reconstruct a withdrawn answer from its question alone.
                if (history.LastOrDefault() is not { Answer.Length: > 0 } last)
                    return new(true, false, [], [], Clarify: true);
                history = [last];
            }
            if (detail != null)
            {
                detail.Route = selected != null ? "Verified list selection" : resolved.Standalone ? "New topic" :
                    resolved.Transform ? "Search for the previous answer’s topic" : "Resolved follow-up";
                detail.Context(prior, history, selected == null, resolved.Transform);
                detail.Dependencies = prior.SelectMany(x => x.Reads ?? []).Concat(dependencies).Distinct().ToArray();
            }
        }
        if (query.Length > 500) query = query[..500].TrimEnd();
        if (dependencies.Length > 0 && !await IsCurrentAsync(request, dependencies, ct))
            return new(true, true, [], []);
        var trace = request.Trace;
        if (detail != null && trace?.CaptureQuery == true && !request.IsPreview && request.Hosted == null)
            detail.Query = query;
        trace?.Stage("Search knowledge");
        var returned = detail == null ? null : new List<KnowledgeHit>();
        var passages = new List<IReadOnlyList<KnowledgeHit>>();
        var previewReads = new List<KnowledgeRead>();
        var unavailable = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(24));
        foreach (var assignment in assigned)
        {
            var library = assignment.Library;
            var read = new KnowledgeRead(library.Id, library.SyncRequestId, null);
            if (request.IsPreview ? library.State != "Ready" : !KnowledgeVisitorAccess.CanSearch(library))
            {
                unavailable = true;
                continue;
            }
            try
            {
                if (request.IsPreview && !await IsCurrentAsync(request, [read], timeout.Token))
                    return new(true, true, [], []);
                if (trace != null) trace.Data.Searches++;
                var hits = await search(request.Agent.AccountId, library.Id,
                    request.Agent.DraftOfId ?? request.Agent.Id, request.Agent.Id, query, timeout.Token, forVisitors: !request.IsPreview);
                if (request.IsPreview) previewReads.Add(read);
                if (trace != null) trace.Data.Hits += hits.Count;
                returned?.AddRange(hits);
                passages.Add(hits.Take(expanded ? KnowledgeExcerpt.FetchCount : PassageLimit).ToList());
            }
            catch (Exception ex) when (ex is KeyNotFoundException or KnowledgeInputException)
            {
                if (trace != null) trace.Data.SearchIssue = (ex as KnowledgeInputException)?.SearchIssue ?? "retrieval_failed";
                unavailable = true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (trace != null) trace.Data.SearchIssue = "search_timeout";
                unavailable = true;
                break;
            }
        }
        trace?.Stage("Select and verify evidence");
        var merged = expanded ? KnowledgeExcerpt.SelectEvidence(passages, query) : Merge(passages);
        detail?.Evidence(returned!, merged);
        // Verify every passage that will enter the answer request, even if the model never cites it.
        if (!request.IsPreview && merged.Any(hit => hit.Read is null)) return new(true, true, [], []);
        var reads = request.IsPreview ? previewReads.ToArray() : merged.Select(hit => hit.Read!).Concat(dependencies).Distinct().ToArray();
        return await IsCurrentAsync(request, reads, ct) ? new(true, unavailable, merged, reads, reference) { History = history } : new(true, true, [], []);
    }

    private static List<KnowledgeHit> Merge(List<IReadOnlyList<KnowledgeHit>> passages)
    {
        // Round robin across libraries so the first library cannot consume the whole budget.
        var merged = new List<KnowledgeHit>();
        var seen = new HashSet<(string Url, Guid? Document, string Text)>();
        var used = 0;
        for (var i = 0; i < PassageLimit && merged.Count < PassageLimit && used < CharacterBudget; i++)
        {
            foreach (var set in passages.Where(s => i < s.Count))
            {
                var hit = set[i];
                if (string.IsNullOrWhiteSpace(hit.Text) || !seen.Add((hit.SourceUrl, hit.DocumentId, hit.Text))) continue;
                var length = Math.Min(hit.Text.Length, CharacterBudget - used);
                if (length <= 0 || merged.Count >= PassageLimit) break;
                merged.Add(hit with { Text = hit.Text[..length] });
                used += length;
            }
        }
        return merged;
    }

    public async Task<bool> IsCurrentAsync(KnowledgeTurn request, IReadOnlyList<KnowledgeRead> reads, CancellationToken ct)
    {
        var agent = request.Agent;
        if (!options.Allows(agent.AccountId)) return false;
        var current = db.Agents.AsNoTracking().Where(a => a.AccountId == agent.AccountId && a.Id == agent.Id && a.DeletedUtc == null
            && db.Accounts.Any(x => x.Id == a.AccountId && x.Status == "Active"));
        if (request.IsPreview)
        {
            if (request.PreviewOwner is not { } owner) return false;
            current = current.Where(a => db.Accounts.Any(x => x.Id == a.AccountId && x.OwnerUserId == owner)
                && (a.DraftOfId != null || !db.Agents.Any(d => d.AccountId == a.AccountId
                    && d.DraftOfId == a.Id && d.DeletedUtc == null)));
        }
        else
        {
            current = current.Where(a => a.DraftOfId == null && a.HasPublished && a.Status == "Enabled" && a.KnowledgeEverPublished);
            if (request.Hosted is { } host)
            {
                if (host.User == Guid.Empty || host.Workspace == Guid.Empty) return false;
                if (host.IntegrationId is { } integration)
                    current = current.Where(a => db.HostedIntegrations.Any(i => i.Id == integration
                        && i.AccountId == a.AccountId && i.AgentId == a.Id && i.Enabled && i.HistoryMode == host.HistoryMode && i.UpdatedUtc == host.UpdatedUtc
                        && db.HostedIntegrationKeys.Any(k => k.IntegrationId == i.Id && k.Id == host.KeyId && k.RevokedUtc == null)));
                else if (host.KeyId is not null) return false;
            }
        }

        if (request.Session is { } session)
        {
            if (!MatchesConversation(request, session)) return false;
            var now = time.GetUtcNow().UtcDateTime;
            var sessions = db.VisitorSessions.Where(s => s.Id == session.Id && s.AgentId == agent.Id
                && s.AccountId == agent.AccountId && s.Mode == session.Mode && s.RevokedUtc == null);
            if (session.Mode == "Signed")
            {
                if (request.Hosted is not { } host || host.HistoryMode != HostedIntegration.ManagedHistory) return false;
                var identity = host.IntegrationId is null ? $"inventory:{host.User:N}:{host.Workspace:N}" : host.User.ToString("N");
                sessions = sessions.Where(s => s.ExternalUserId == identity && s.ExternalSessionId == host.Workspace
                    && s.HostedIntegrationId == host.IntegrationId);
            }
            else
            {
                if (request.Hosted is not null || session.Mode is not ("Public" or "Preview")) return false;
                sessions = sessions.Where(s => s.ExpiresUtc > now);
                if (session.Mode == "Public")
                    current = current.Where(a => a.IdentityMode == "Public" && a.Origins.Any(o => o.Origin == session.HostOrigin));
            }
            if (!await sessions.AnyAsync(ct)) return false;
        }
        else if (request.Hosted is not { HistoryMode: "Host" } || request.Conversation is not null) return false;

        var stamp = await current.Select(a => a.ConcurrencyStamp).SingleOrDefaultAsync(ct);
        if (stamp is null || !stamp.AsSpan().SequenceEqual(agent.ConcurrencyStamp)) return false;
        if (reads.Count == 0) return true;

        var ids = reads.Select(x => x.LibraryId).ToArray();
        if (!request.IsPreview)
        {
            var approved = await KnowledgeVisitorAccess.CurrentReadsAsync(db, agent.AccountId, agent.Id, ids, ct);
            return reads.All(approved.Contains);
        }
        var ready = await Bindings(request).Where(x => ids.Contains(x.Library.Id)
                && x.Library.State == "Ready" && x.Library.KnowledgeBaseId != null)
            .Select(x => new KnowledgeRead(x.Library.Id, x.Library.SyncRequestId, null)).ToListAsync(ct);
        return ready.Count == reads.Count && reads.All(ready.Contains);
    }

    private static bool MatchesConversation(KnowledgeTurn request, VisitorSession session)
    {
        var a = request.Agent;
        var c = request.Conversation;
        return session.AccountId == a.AccountId && session.AgentId == a.Id
            && c is not null && c.AccountId == a.AccountId && c.AgentId == a.Id
            && c.HostedIntegrationId == session.HostedIntegrationId && c.ExternalUserId == session.ExternalUserId
            && (session.ExternalSessionId is null ? c.VisitorSessionId == session.Id : c.ExternalSessionId == session.ExternalSessionId);
    }

    private IQueryable<Binding> Bindings(KnowledgeTurn request) =>
        from library in db.KnowledgeLibraries.AsNoTracking()
        join link in db.AgentKnowledgeLibraries on new { library.AccountId, LibraryId = library.Id } equals new { link.AccountId, link.LibraryId }
        where library.AccountId == request.Agent.AccountId && link.AgentId == request.Agent.Id
            && (request.IsPreview || link.VisitorSourceGrantsJson != null)
        select new Binding { Library = library };

    private sealed class Binding
    {
        public KnowledgeLibrary Library { get; init; } = null!;
    }
}
