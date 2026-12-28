using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TranscriptsModel(BlabboDbContext db, ICurrentAccountAccessor accounts,
    DiagnosticWriter writer, IConversationService history) : PageModel
{
    public Guid? Focus { get; private set; }
    public string? Notice { get; private set; }
    public int Days => writer.Days;
    public bool Recording => writer.Enabled;
    public List<TurnDiagnostic> Traces { get; private set; } = [];
    public Dictionary<Guid, MessageView> Visible { get; private set; } = [];
    public Guid AgentId { get; private set; }
    public string AgentName { get; private set; } = "";
    public IReadOnlyList<Conversation> Conversations { get; private set; } = [];
    public IReadOnlyDictionary<Guid, int> ToolCounts { get; private set; } = new Dictionary<Guid, int>();
    public HashSet<Guid> Previews { get; private set; } = [];
    public Conversation? Selected { get; private set; }
    public IReadOnlyList<ConversationMessage> Messages { get; private set; } = [];
    public IReadOnlyList<ToolExecution> Executions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? conversationId, string? trace, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.AccountId == account.Id && a.DeletedUtc == null && a.DraftOfId == null, ct);
        if (agent == null) return NotFound();
        AgentId = id; AgentName = agent.Name;

        var agentIds = db.Agents.Where(a => a.Id == id || a.DraftOfId == id).Select(a => a.Id);
        var scoped = db.Conversations.AsNoTracking().Where(c =>
            c.AccountId == account.Id && agentIds.Contains(c.AgentId) && c.DeletedUtc == null);
        var cutoff = DateTime.UtcNow.AddDays(-Days);
        var reports = db.TurnDiagnostics.AsNoTracking().Where(x => x.AccountId == account.Id
            && x.AgentId == id && x.CreatedUtc >= cutoff);
        if (!string.IsNullOrWhiteSpace(trace))
        {
            var found = Guid.TryParse(trace, out var key)
                ? await reports.SingleOrDefaultAsync(x => x.Id == key, ct) : null;
            if (found == null || found.ConversationId.HasValue && !await scoped.AnyAsync(x => x.Id == found.ConversationId, ct))
                Notice = "No matching trace for this agent. Check the ID and retention period.";
            else
            {
                Focus = found.Id;
                conversationId = found.ConversationId;
                if (!conversationId.HasValue) Traces.Add(found);
            }
        }
        if (conversationId == null)
        {
            if (Focus == null)
                Traces = await reports.Where(x => x.ConversationId == null)
                    .OrderByDescending(x => x.CreatedUtc).Take(20).ToListAsync(ct);
            Conversations = await scoped
                .OrderByDescending(c => c.UpdatedUtc).Take(100).ToListAsync(ct);
            var ids = Conversations.Select(c => c.Id).ToList();
            await LoadPreviewsAsync(account.Id, Conversations, ct);
            ToolCounts = await db.ToolExecutions.AsNoTracking().Where(t => t.AccountId == account.Id && ids.Contains(t.ConversationId))
                .GroupBy(t => t.ConversationId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
            return Page();
        }

        Selected = await scoped.FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        if (Selected == null) return NotFound();
        await LoadPreviewsAsync(account.Id, [Selected], ct);
        Traces = await reports.Where(x => x.ConversationId == Selected.Id)
            .OrderBy(x => x.CreatedUtc).ToListAsync(ct);
        Visible = (await history.MessagesAsync(Selected, ct)).ToDictionary(m => m.Id);
        Messages = await db.ConversationMessages.AsNoTracking()
            .Where(m => m.ConversationId == Selected.Id && m.AccountId == account.Id && m.DisplayText != "")
            .OrderBy(m => m.Sequence).ToListAsync(ct);
        Executions = await db.ToolExecutions.AsNoTracking()
            .Where(t => t.ConversationId == Selected.Id && t.AccountId == account.Id).OrderBy(t => t.RequestedUtc).ToListAsync(ct);
        return Page();
    }
    private async Task LoadPreviewsAsync(Guid accountId, IReadOnlyList<Conversation> conversations, CancellationToken ct)
    {
        var sessions = conversations.Select(c => c.VisitorSessionId).Distinct().ToArray();
        var previewSessions = await db.VisitorSessions.AsNoTracking()
            .Where(s => s.AccountId == accountId && s.Mode == "Preview" && sessions.Contains(s.Id))
            .Select(s => s.Id).ToListAsync(ct);
        Previews = conversations.Where(c => previewSessions.Contains(c.VisitorSessionId)).Select(c => c.Id).ToHashSet();
    }
}
