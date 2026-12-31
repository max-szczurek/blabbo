using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SourcePerformanceModel(BlabboDbContext db, ICurrentAccountAccessor accounts,
    KnowledgeOptions knowledge, DiagnosticWriter diagnostics, IConfiguration config, TimeProvider clock) : PageModel
{
    public sealed record Row(string Name, int Retrieved, int Selected, int Cited, bool Rare);
    private sealed record Observation(KnowledgeRead Read, Guid Turn, DateTime Time, bool Selected, bool Cited);

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string Traffic { get; private set; } = "";
    public int Days => diagnostics.Days;
    public bool Recording => diagnostics.Enabled;
    public int Unknown { get; private set; }
    public int Sample { get; private set; }
    public List<Row> Rows { get; } = [];

    public static bool RarelyCited(int selected, int cited, TimeSpan span) =>
        selected >= 20 && cited * 10 < selected && span >= TimeSpan.FromDays(7);

    public async Task<IActionResult> OnGetAsync(Guid id, string traffic = "visitors", CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !knowledge.Allows(account.Id) || !config.GetValue("Blabbo:Analytics:Enabled", true)
            || !config.GetValue("Blabbo:Analytics:SourcePerformance", true)
            || traffic is not ("visitors" or "preview" or "published")) return NotFound();
        var owner = account.Id;
        var owned = db.Agents.Where(a => a.AccountId == owner && a.DeletedUtc == null);
        var name = await owned.Where(a => a.Id == id && a.DraftOfId == null).Select(a => a.Name).SingleOrDefaultAsync(ct);
        if (name == null) return NotFound();
        Name = name;
        Id = id;
        Traffic = traffic;
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-Days);
        var chats = db.Conversations.Where(c => c.AccountId == owner && c.DeletedUtc == null &&
            owned.Any(a => a.Id == c.AgentId && (a.Id == id || a.DraftOfId == id)));
        var reports = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == owner && t.AgentId == id
                && t.CreatedUtc >= since && (t.ConversationId == null || chats.Any(c => c.Id == t.ConversationId)))
            .OrderByDescending(t => t.CreatedUtc).ThenByDescending(t => t.Id).Take(500).ToListAsync(ct);
        var observations = new List<Observation>();
        foreach (var row in reports)
        {
            var report = TraceReport.Read(row.Payload);
            if (report == null || report.Searches == 0 || traffic != (report.Mode switch
                {
                    "Widget" or "Blabbo-managed" or "Host-managed" => "visitors",
                    "Preview" or "Draft test" => "preview",
                    "Published test" => "published",
                    _ => null
                })) continue;
            Sample++;
            // Missing attribution must not turn a citation into a negative observation.
            if (report.Outcome is not ("grounded" or "uncited" or "no_evidence" or "clarify")
                || diagnostics.Open(row) is not { Retrieved: { } retrieved, Selected: { } selected, Cited: { } cited }
                || (report.Outcome == "grounded") != (cited.Length > 0)
                || cited.Length > report.Citations || (report.Hits > 0 && retrieved.Length == 0)
                || selected.Except(retrieved).Any()
                || cited.Any(source => selected.Count(r => r.SourceId == source) != 1))
            {
                Unknown++;
                continue;
            }
            foreach (var read in retrieved)
                observations.Add(new(read, row.TurnId ?? row.Id, row.CreatedUtc, selected.Contains(read),
                    read.SourceId is Guid source && cited.Contains(source)));
        }
        var names = await KnowledgeInspection.ResolveAsync(db, owner, id,
            observations.Select(o => o.Read).Distinct().ToArray(), traffic == "preview", ct);
        foreach (var group in observations.Where(o => names.ContainsKey(o.Read)).GroupBy(o => o.Read)
                     .OrderBy(g => names[g.Key]).ThenBy(g => g.Key.SourceId))
        {
            var turns = group.GroupBy(o => o.Turn).ToArray();
            var selections = turns.Where(t => t.Any(o => o.Selected)).Select(t => t.Min(o => o.Time)).ToArray();
            var count = turns.Count(t => t.Any(o => o.Cited));
            var label = names[group.Key];
            if (names.Values.Count(n => n == label) > 1)
                label += " · " + group.Key.SourceId!.Value.ToString("N")[^8..];
            Rows.Add(new(label, turns.Length, selections.Length, count, Unknown == 0 && selections.Length > 0
                && RarelyCited(selections.Length, count, selections.Max() - selections.Min())));
        }
        return Page();
    }
}
