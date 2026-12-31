using System.Security.Cryptography;
using System.Text;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GapsModel(BlabboDbContext db, ICurrentAccountAccessor accounts, KnowledgeOptions knowledge,
    DiagnosticWriter diagnostics, IConfiguration config, TimeProvider clock) : PageModel
{
    public sealed record Example(Guid Trace, Guid Chat, Guid Turn, string Text, DateTime Time, string Mode);
    public sealed record Card(Guid Id,bool Tests,bool Recording,Group Group);
    public sealed record Group(string Reason, byte? Review, Example[] Items)
    {
        public Example Latest => Items[0];
        public string Key => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            $"{Review}|" + string.Join(",", Items.Select(i => i.Trace)))));
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public int Days => diagnostics.Days;
    public bool Recording => diagnostics.Enabled;
    public bool Grouping => config.GetValue("Blabbo:Analytics:GroupQuestions", true);
    public bool Tests { get; private set; }
    public int Sample { get; private set; }
    public int Missing { get; private set; }
    public Group[] Groups { get; private set; } = [];
    public Dictionary<string,int> Host { get; } = [];
    public Dictionary<string,int> Problems { get; } = [];
    [TempData] public string? Notice { get; set; }

    public static string? Reason(TraceReport report) => (report.SearchIssue ?? report.Outcome) switch
    {
        "no_evidence" => "No matching evidence",
        "uncited" => "No usable citation",
        "clarify" => "Clarification needed",
        "deployment_limit" or "library_limit" or "daily_limit" or "rate_limited" => "Capacity limit",
        "timeout" or "search_timeout" => "Timeout",
        "agent_unavailable" or "access_changed" or "unavailable" or "retrieval_failed" or "busy"
            or "upstream_error" or "internal_error" or "output_limit" or "iteration_limit" => "Service or configuration problem",
        _ => report.SearchIssue == null ? null : "Search problem"
    };

    public static string Normalize(string text) =>
        string.Join(" ",text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('?').TrimEnd().ToUpperInvariant();

    private IQueryable<TurnDiagnostic> Recent(Guid owner)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-Days);
        return db.TurnDiagnostics.Where(t => t.AccountId == owner && t.AgentId == Id && t.CreatedUtc >= since);
    }

    private async Task<Guid?> Load(Guid id, bool tests, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !knowledge.Allows(account.Id) || !config.GetValue("Blabbo:Analytics:Enabled",true)) return null;
        var owner = account.Id;
        var owned = db.Agents.Where(a => a.AccountId == owner && a.DeletedUtc == null);
        var name = await owned.Where(a => a.Id == id && a.DraftOfId == null).Select(a => a.Name).SingleOrDefaultAsync(ct);
        if (name == null) return null;
        Name = name;
        Id = id;
        Tests = tests;
        var chats = db.Conversations.Where(c => c.AccountId == owner && c.DeletedUtc == null &&
            owned.Any(a => a.Id == c.AgentId && (a.Id == id || a.DraftOfId == id)));
        var rows = await Recent(owner).Where(t => t.ConversationId == null || chats.Any(c => c.Id == t.ConversationId))
            .OrderByDescending(t => t.CreatedUtc).ThenByDescending(t => t.Id).Take(500)
            .Select(t => new { t.Id,t.ConversationId,t.TurnId,t.CreatedUtc,t.Payload,t.GapReview }).ToListAsync(ct);
        var pending = new List<(Guid Id, Guid Chat, Guid Turn, DateTime Time, string Mode, string Reason, byte? Review)>();
        foreach (var row in rows)
        {
            var report = TraceReport.Read(row.Payload);
            if (report == null || !(tests ? report.Mode is "Preview" or "Draft test" or "Published test" :
                report.Mode is "Widget" or "Blabbo-managed" or "Host-managed")) continue;
            Sample++;
            if (Reason(report) is not string reason) continue;
            if (report.Mode == "Host-managed")
                Host[reason] = Host.GetValueOrDefault(reason) + 1;
            else if (report.SearchIssue != null || report.Outcome is not ("no_evidence" or "uncited" or "clarify"))
                Problems[reason] = Problems.GetValueOrDefault(reason) + 1;
            else if (row.ConversationId is Guid chat && row.TurnId is Guid turn)
                pending.Add((row.Id,chat,turn,row.CreatedUtc,report.Mode,reason,row.GapReview));
            else Missing++;
        }
        if (pending.Count == 0) return owner;
        var chatIds = pending.Select(x => x.Chat).Distinct().ToArray();
        var ids = pending.Select(x => x.Turn).Distinct().ToArray();
        // Only original visitor text, never attachment payloads, tool results or knowledge-derived content.
        var messages = await db.ConversationMessages.Where(m => m.AccountId == owner && m.Role == "user" &&
                chatIds.Contains(m.ConversationId) && ids.Contains(m.TurnId) && m.KnowledgeReadsJson == null && !m.IsIncomplete && m.DisplayText != "" &&
                chats.Any(c => c.Id == m.ConversationId))
            .Select(m => new { m.ConversationId,m.TurnId,m.Sequence,m.DisplayText, ToolResult=m.ContentJson.Contains("\"tool_result\"") }).ToListAsync(ct);
        var visible = messages.Where(m => !m.ToolResult)
            .OrderBy(m => m.Sequence).ToLookup(m => (m.ConversationId,m.TurnId),m => m.DisplayText);
        var examples = new List<(string Reason, byte? Review, Example Item)>();
        foreach (var p in pending)
        {
            var question = visible[(p.Chat,p.Turn)].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(question)) { Missing++; continue; }
            examples.Add((p.Reason,p.Review,new(p.Id,p.Chat,p.Turn,question,p.Time,p.Mode)));
        }
        Groups = examples.GroupBy(e => (e.Reason,e.Review,
                Question: Grouping ? Normalize(e.Item.Text) : e.Item.Trace.ToString(),
                Context: e.Reason == "Clarification needed" ? e.Item.Chat : Guid.Empty))
            .Select(g => new Group(g.Key.Reason,g.Key.Review,g.Select(e => e.Item).ToArray()))
            .OrderByDescending(g => g.Items.Length).ThenByDescending(g => g.Latest.Time).ToArray();
        return owner;
    }

    public async Task<IActionResult> OnGetAsync(Guid id,bool tests,CancellationToken ct) =>
        await Load(id,tests,ct) == null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync(Guid id,bool tests,string key,string operation,CancellationToken ct)
    {
        if (await Load(id,tests,ct) is not Guid owner) return NotFound();
        if (operation is not ("review" or "dismiss" or "reopen")) return BadRequest();
        var group = Groups.FirstOrDefault(g => g.Key == key);
        if (group == null) return ConflictResult();
        byte? value = operation switch { "review" => 1, "dismiss" => 2, _ => null };
        var ids = group.Items.Select(i => i.Trace).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await Recent(owner).Where(t => ids.Contains(t.Id) && t.GapReview == group.Review)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.GapReview,value),ct);
        if (changed != ids.Length) return ConflictResult();
        await tx.CommitAsync(ct);
        Notice = $"{changed} occurrence(s) updated.";
        return RedirectToPage(new { id,tests });
    }

    private static IActionResult ConflictResult() => new ConflictObjectResult("Questions changed. Reload and review again.");
}
