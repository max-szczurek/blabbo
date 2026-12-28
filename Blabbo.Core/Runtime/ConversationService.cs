using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Runtime;

public sealed record MessageView(Guid Id, string Role, string Text, bool Incomplete, DateTime CreatedUtc, IReadOnlyList<CitationSource>? Citations = null,
    IReadOnlyList<ChatAttachmentView>? Attachments = null);
public sealed record ConversationView(Guid Id, string Title, DateTime UpdatedUtc);

public interface IConversationService
{
    Task<Conversation> CreateAsync(VisitorSession session, CancellationToken ct = default);
    Task<IReadOnlyList<ConversationView>> ListAsync(VisitorSession session, CancellationToken ct = default);
    Task<Conversation?> GetOwnedAsync(VisitorSession session, Guid conversationId, CancellationToken ct = default);
    Task<IReadOnlyList<MessageView>> MessagesAsync(Conversation conversation, CancellationToken ct = default);
    Task<bool> TryBeginTurnAsync(Conversation c, Guid turnId, TimeSpan lease, CancellationToken ct = default);
    Task EndTurnAsync(Conversation c, Guid turnId, CancellationToken ct = default);
    Task<ConversationMessage> AppendAsync(Conversation c, ConversationMessage m, CancellationToken ct = default);
    Task<IReadOnlyList<JsonNode>> HistoryAsync(Conversation c, int charBudget, CancellationToken ct = default, bool selectingOrdinaryItem = false);
}

public sealed class ConversationService(BlabboDbContext db, TimeProvider time, KnowledgeOptions? knowledge = null) : IConversationService
{
    public const int DefaultHistoryChars = 400_000;

    public async Task<Conversation> CreateAsync(VisitorSession session, CancellationToken ct = default)
    {
        var c = new Conversation
        {
            AccountId = session.AccountId, AgentId = session.AgentId, VisitorSessionId = session.Id,
            ExternalUserId = session.ExternalUserId, ExternalSessionId = session.ExternalSessionId,
            HostedIntegrationId = session.HostedIntegrationId,
        };
        db.Conversations.Add(c);
        await db.SaveChangesAsync(ct);
        return c;
    }

    public async Task<IReadOnlyList<ConversationView>> ListAsync(VisitorSession session, CancellationToken ct = default) =>
        await db.Conversations.AsNoTracking()
            .Where(c => c.AccountId == session.AccountId && c.AgentId == session.AgentId && c.ExternalUserId == session.ExternalUserId && c.HostedIntegrationId == session.HostedIntegrationId && c.DeletedUtc == null && c.MessageCount > 0
                && (session.ExternalSessionId == null ? c.VisitorSessionId == session.Id : c.ExternalSessionId == session.ExternalSessionId))
            .OrderByDescending(c => c.UpdatedUtc).Take(50)
            .Select(c => new ConversationView(c.Id, c.Title, c.UpdatedUtc)).ToListAsync(ct);

    /// <summary>Returns the conversation only if it belongs to this exact session; callers answer 404 otherwise.</summary>
    public Task<Conversation?> GetOwnedAsync(VisitorSession session, Guid conversationId, CancellationToken ct = default) =>
        db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId && c.AccountId == session.AccountId && c.AgentId == session.AgentId && c.ExternalUserId == session.ExternalUserId && c.HostedIntegrationId == session.HostedIntegrationId && c.DeletedUtc == null
            && (session.ExternalSessionId == null ? c.VisitorSessionId == session.Id : c.ExternalSessionId == session.ExternalSessionId), ct);

    public async Task<IReadOnlyList<MessageView>> MessagesAsync(Conversation conversation, CancellationToken ct = default)
    {
        var rows = await db.ConversationMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id)
            .OrderBy(m => m.Sequence)
            .Select(m => new { m.Id, m.TurnId, m.Role, m.DisplayText, m.ContentJson, m.IsIncomplete, m.CreatedUtc, m.CitationsJson, m.KnowledgeReadsJson }).ToListAsync(ct);
        var visible = new HashSet<KnowledgeRead>();
        if (knowledge?.Allows(conversation.AccountId) == true && rows.Any(r => r.KnowledgeReadsJson is not null))
        {
            var approved = await (from link in db.AgentKnowledgeLibraries
                join library in db.KnowledgeLibraries on new { link.AccountId, link.LibraryId } equals new { library.AccountId, LibraryId = library.Id }
                join agent in db.Agents on new { link.AccountId, Id = link.AgentId } equals new { agent.AccountId, agent.Id }
                where link.AccountId == conversation.AccountId && link.AgentId == conversation.AgentId
                    && link.VisitorGrantId != null && link.VisitorSourcesJson != null && link.VisitorSourceSetVersion == library.SourceSetVersion
                    && library.State == "Ready" && library.KnowledgeBaseId != null
                    && agent.HasPublished && agent.DraftOfId == null && agent.Status == "Enabled" && agent.DeletedUtc == null
                select new KnowledgeRead(library.Id, library.SyncRequestId, link.VisitorGrantId)).ToListAsync(ct);
            visible.UnionWith(approved);
            var libraryIds = await db.AgentKnowledgeLibraries.Where(link => link.AccountId == conversation.AccountId
                    && link.AgentId == conversation.AgentId && link.VisitorSourceGrantsJson != null)
                .Select(link => link.LibraryId).ToArrayAsync(ct);
            if (libraryIds.Length > 0)
                visible.UnionWith(await KnowledgeVisitorAccess.CurrentReadsAsync(db, conversation.AccountId, conversation.AgentId, libraryIds, ct));
        }
        var files = (await db.ChatAttachments.AsNoTracking()
            .Where(file => file.ConversationId == conversation.Id && file.TurnId != null).ToListAsync(ct))
            .ToLookup(file => file.TurnId, ManagedAttachments.View);
        return rows.Where(r => r.Role == "assistant" || IsVisitorText(r.ContentJson))
            .Where(r => r.DisplayText.Length > 0 || r.Role == "assistant" && r.IsIncomplete)
            .Select(r =>
            {
                var available = r.KnowledgeReadsJson is null || CanReplay(r.KnowledgeReadsJson, visible);
                return new MessageView(r.Id, r.Role, available ? r.DisplayText : "The documentation used for this answer is no longer available.",
                    r.IsIncomplete, r.CreatedUtc, available ? ParseCitations(r.CitationsJson) : null,
                    r.Role == "user" && files.Contains(r.TurnId) ? files[r.TurnId].ToArray() : null);
            }).ToList();
    }

    public async Task<bool> TryBeginTurnAsync(Conversation c, Guid turnId, TimeSpan lease, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var expires = now + lease;
        var rows = await db.Conversations
            .Where(x => x.Id == c.Id && x.AccountId == c.AccountId && (x.ActiveTurnId == null || x.ActiveTurnExpiresUtc < now))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.ActiveTurnId, turnId).SetProperty(x => x.ActiveTurnExpiresUtc, expires), ct);
        return rows == 1;
    }

    public Task EndTurnAsync(Conversation c, Guid turnId, CancellationToken ct = default) =>
        db.Conversations.Where(x => x.Id == c.Id && x.ActiveTurnId == turnId)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.ActiveTurnId, (Guid?)null).SetProperty(x => x.ActiveTurnExpiresUtc, (DateTime?)null), ct);

    /// <summary>Appends under the per-conversation turn lock, which serialises sequence allocation.</summary>
    public async Task<ConversationMessage> AppendAsync(Conversation c, ConversationMessage m, CancellationToken ct = default)
    {
        var next = (await db.ConversationMessages.Where(x => x.ConversationId == c.Id).MaxAsync(x => (int?)x.Sequence, ct) ?? 0) + 1;
        m.AccountId = c.AccountId; m.ConversationId = c.Id; m.Sequence = next;
        db.ConversationMessages.Add(m);
        await db.SaveChangesAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var title = c.Title.Length == 0 && m.Role == "user" && IsVisitorText(m.ContentJson) ? Truncate(m.DisplayText, 80) : null;
        await db.Conversations.Where(x => x.Id == c.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.MessageCount, x => x.MessageCount + 1)
                .SetProperty(x => x.UpdatedUtc, now)
                .SetProperty(x => x.Title, x => title ?? x.Title), ct);
        if (title != null) c.Title = title;
        return m;
    }

    /// <summary>
    /// Complete messages in order, with whole turns dropped oldest-first when over budget so tool_use /
    /// tool_result pairs are never split. Incomplete assistant messages are display-only.
    /// </summary>
    public async Task<IReadOnlyList<JsonNode>> HistoryAsync(Conversation c, int charBudget, CancellationToken ct = default, bool selectingOrdinaryItem = false)
    {
        // A tool-enabled request must not replay text generated from untrusted knowledge documents.
        // Normally keep the initiating question and the role boundary. Never feed a
        // restricted answer (even a legacy one without read metadata) to tools.
        var completed = System.Text.Json.JsonSerializer.Serialize(new[] { new { type = "text", text = ConversationWindow.CompletedTurn } });
        var rows = await db.ConversationMessages.AsNoTracking()
            .Where(m => m.AccountId == c.AccountId && m.ConversationId == c.Id && !m.IsIncomplete)
            .OrderBy(m => m.Sequence).Select(m => new { m.TurnId, m.Role,
                Restricted = m.KnowledgePreview || m.KnowledgeReadsJson != null,
                ContentJson = m.KnowledgePreview || m.KnowledgeReadsJson != null
                    ? completed
                    : m.ContentJson }).ToListAsync(ct);
        // On a list selection the intervening documentation question has already
        // been answered. Omit the entire exchange, keeping ordinary tool pairs intact.
        var turns = rows.GroupBy(r => r.TurnId)
            .Where(g => !selectingOrdinaryItem || !g.Any(r => r.Restricted))
            .Select(g => g.ToList()).ToList();
        var total = turns.Sum(t => t.Sum(r => r.ContentJson.Length));
        var skip = 0;
        while (total > charBudget && skip < turns.Count - 1)
            total -= turns[skip++].Sum(r => r.ContentJson.Length);
        return turns.Skip(skip).SelectMany(t => t)
            .Select(r => (JsonNode)new JsonObject { ["role"] = r.Role, ["content"] = JsonNode.Parse(r.ContentJson) }).ToList();
    }

    private static bool CanReplay(string json, HashSet<KnowledgeRead> current)
    {
        try
        {
            var reads = System.Text.Json.JsonSerializer.Deserialize<List<KnowledgeRead>>(json);
            return reads is { Count: > 0 } && reads.All(current.Contains);
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static IReadOnlyList<CitationSource>? ParseCitations(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<List<CitationSource>>(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static bool IsVisitorText(string contentJson) =>
        !contentJson.Contains("\"tool_result\"", StringComparison.Ordinal);

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}
