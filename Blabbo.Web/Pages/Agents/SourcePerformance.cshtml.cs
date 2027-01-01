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
    KnowledgeOptions knowledge, DiagnosticWriter diagnostics, IConfiguration config, OwnerPerformance performance) : PageModel
{
    public sealed record Row(string Name, int Retrieved, int Selected, int Cited, bool Rare);

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string Traffic { get; private set; } = "";
    public int Days => diagnostics.Days;
    public bool Recording => diagnostics.Enabled;
    public int Unknown { get; private set; }
    public int Sample { get; private set; }
    public List<Row> Rows { get; private set; } = [];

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
        (Rows, Sample, Unknown) = await performance.SourcesAsync(owner, id, traffic, ct);
        return Page();
    }
}
