using Blabbo.Core.Data;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AlertsModel(BlabboDbContext db, ICurrentAccountAccessor accounts, OwnerAlerts alerts,
    OwnerAlertOptions options, IAccountEmail mail) : PageModel
{
    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string? Email { get; private set; }
    public string? Reviewed => Email == null ? null : OwnerAlertOptions.Fingerprint(Email);
    public OwnerAlertPreference? Preference { get; private set; }
    public bool Available => options.Dispatch && options.Agents.Contains(Id) && mail.Available;
    public List<OwnerAlertDelivery> Recent { get; private set; } = [];
    [TempData] public string? Notice { get; set; }

    private async Task<Guid?> OwnerAsync(Guid id,CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return null;
        var agent = await db.Agents.AsNoTracking().Where(a => a.AccountId == account.Id &&
            a.Id == id && a.DraftOfId == null && a.DeletedUtc == null).Select(a => a.Name).SingleOrDefaultAsync(ct);
        if (agent == null) return null;
        Id = id;
        Name = agent;
        return account.Id;
    }

    public async Task<IActionResult> OnGetAsync(Guid id,CancellationToken ct)
    {
        if (await OwnerAsync(id,ct) is not Guid owner) return NotFound();
        Email = await alerts.Recipient(owner,id,ct);
        Preference = await db.Set<OwnerAlertPreference>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.AccountId == owner && p.AgentId == id,ct);
        Recent = await db.Set<OwnerAlertDelivery>().AsNoTracking().Where(d => d.AccountId == owner && d.AgentId == id)
            .OrderByDescending(d => d.CreatedUtc).Take(5).ToListAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id,string operation,Guid revision,string? reviewed,
        string[] resources,CancellationToken ct)
    {
        if (await OwnerAsync(id,ct) is not Guid owner) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            Notice = !Available && operation is not ("mute" or "unsubscribe") ? "Alerts are unavailable." :
                await alerts.Change(owner,id,operation,revision,reviewed,resources,ct);
        }
        catch (DbUpdateException) { Notice = "Could not save. Reload and review your settings."; }
        return RedirectToPage(new { id });
    }
}
