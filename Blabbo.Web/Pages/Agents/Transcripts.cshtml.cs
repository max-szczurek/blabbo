using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Core.Knowledge;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TranscriptsModel(BlabboDbContext db, ICurrentAccountAccessor accounts,
    DiagnosticWriter writer, IConversationService history, KnowledgeOptions knowledge) : PageModel
{
    public bool CanTest { get; private set; }
    public bool CanContinue { get; private set; }
    private readonly Dictionary<Guid, KnowledgeInspection> details = [];
    private Dictionary<KnowledgeRead, string> names = [];
    private Dictionary<Guid, string> questions = [];

    public TracePanel Panel(TurnDiagnostic row) => new(row, row.Id == Focus)
    {
        CanTest = CanTest, Detail = details.GetValueOrDefault(row.Id), Names = names, Questions = questions,
        Original = row.TurnId is Guid turn ? questions.GetValueOrDefault(turn) : null
    };

    private async Task LoadDetails(Guid account, CancellationToken ct)
    {
        if (!knowledge.Allows(account)) return;
        foreach (var row in Traces)
            if (writer.Open(row) is { } detail) details[row.Id] = detail;
        names = await KnowledgeInspection.CurrentNamesAsync(db, account, AgentId, details.Values, ct);
    }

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
        CanTest = knowledge.Allows(account.Id) && writer.Enabled;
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
            await LoadDetails(account.Id, ct);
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
        questions = Messages.Where(m => m.Role == "user" && Visible.ContainsKey(m.Id))
            .GroupBy(m => m.TurnId).ToDictionary(g => g.Key, g => g.First().DisplayText);
        CanContinue = CanTest && Traces.Any(t => TraceReport.Read(t.Payload)?.Mode == "Published test");
        await LoadDetails(account.Id, ct);
        Executions = await db.ToolExecutions.AsNoTracking()
            .Where(t => t.ConversationId == Selected.Id && t.AccountId == account.Id).OrderBy(t => t.RequestedUtc).ToListAsync(ct);
        return Page();
    }
    public async Task<IActionResult> OnPostTestAsync(Guid id, string question, bool published, bool capture,
        Guid? resume, [FromServices] IAgentService agents, [FromServices] AgentDraftService drafts,
        [FromServices] IVisitorSessionService sessions, [FromServices] IChatTurnService turns, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        var root = await agents.GetAsync(account.Id, id, ct);
        if (root == null || !writer.Enabled || !knowledge.Allows(account.Id)) return NotFound();
        var agent = published ? root : await drafts.FindAsync(account.Id, id, ct) ?? root;
        var origin = root.Origins.FirstOrDefault()?.Origin;
        if (published && (root.Status != "Enabled" || !root.HasPublished || root.IdentityMode != "Public" ||
            !root.KnowledgeEverPublished || origin == null)) return BadRequest("Published tests need an enabled public knowledge agent with an allowed site.");
        if (string.IsNullOrWhiteSpace(question) || question.Length > 4000) return BadRequest("Enter a question up to 4,000 characters.");

        VisitorSession session;
        Conversation conversation;
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        if (resume is Guid chat)
        {
            // Only continue an isolated session started by this owner test. Never
            // append messages to a customer conversation, even with a valid ID.
            var cutoff = DateTime.UtcNow.AddDays(-writer.Days);
            var first = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == account.Id &&
                t.AgentId == id && t.ConversationId == chat && t.CreatedUtc >= cutoff)
                .OrderBy(t => t.CreatedUtc).Select(t => t.Payload).FirstOrDefaultAsync(ct);
            if (!published || first == null || TraceReport.Read(first)?.Mode != "Published test") return NotFound();
            var pair = await (from c in db.Conversations
                join s in db.VisitorSessions on c.VisitorSessionId equals s.Id
                where c.Id == chat && c.AccountId == account.Id && c.AgentId == id && c.DeletedUtc == null &&
                    s.AccountId == account.Id && s.AgentId == id && s.Mode == "Public" && s.ExpiresUtc > DateTime.UtcNow &&
                    s.RevokedUtc == null && c.HostedIntegrationId == null
                select new { c, s }).SingleOrDefaultAsync(ct);
            if (pair == null) return NotFound();
            (session, conversation) = (pair.s, pair.c);
        }
        else
        {
            session = (await sessions.CreateAsync(agent, published ? "Public" : "Preview",
                published ? origin! : $"{Request.Scheme}://{Request.Host}", ip, ct: ct)).Session;
            conversation = await history.CreateAsync(session, ct);
        }

        var result = await turns.PrepareAsync(new TurnRequest(agent, session, conversation, question, null, ip,
            PreviewOwnerUserId: published ? null : account.OwnerUserId, KnowledgeTest: true,
            CaptureQuery: published && capture), ct);
        if (result.Rejection is { } reject) return StatusCode(reject.Status, reject.Message);
        var handle = result.Handle!;
        using var stop = ct.Register(handle.Cancel);
        await handle.Completion;
        // The asynchronous writer can complete after the answer.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (await db.TurnDiagnostics.AnyAsync(t => t.AccountId == account.Id && t.Id == handle.TraceId, ct)) break;
            await Task.Delay(100, ct);
        }
        return RedirectToPage(new { id, conversationId = conversation.Id, trace = handle.TraceId });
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
