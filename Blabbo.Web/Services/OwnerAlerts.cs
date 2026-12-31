using System.Security.Cryptography;
using System.Text;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class OwnerAlertOptions(IConfiguration config)
{
    public static readonly IReadOnlyDictionary<string,string> Types = new Dictionary<string,string>
    {
        ["daily-turns"]="Daily turns", ["daily-tokens"]="Daily tokens",
        ["session-hour"]="Hourly session usage", ["ip-hour"]="Hourly IP usage",
        ["user-hour"]="Hourly hosted user usage", ["rejection-burst"]="Repeated rejections",
        ["provider-busy"]="Provider busy"
    };

    public Guid[] Agents { get; } = (config["AgentAlerts:ExpandedAgentIds"] ?? "").Split(',')
        .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToArray();
    public bool Dispatch => config.GetValue("AgentAlerts:OwnerEmailEnabled", false);
    public static string Fingerprint(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToUpperInvariant())));
}

public sealed class OwnerAlerts(BlabboDbContext db, OwnerAlertOptions options, TimeProvider clock)
{
    public Task<string?> Recipient(Guid owner, Guid agent, CancellationToken ct) =>
        (from a in db.Agents
         join account in db.Accounts on a.AccountId equals account.Id
         join user in db.Users on account.OwnerUserId equals user.Id
         where a.Id == agent && a.AccountId == owner && a.DeletedUtc == null && a.DraftOfId == null &&
             account.Status == "Active" && user.EmailConfirmed
         select user.Email).SingleOrDefaultAsync(ct);

    public async Task<string> Change(Guid owner, Guid agent, string action, Guid revision, string? reviewed,
        IEnumerable<string> resources, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var pref = await db.Set<OwnerAlertPreference>().SingleOrDefaultAsync(p =>
            p.AgentId == agent && p.AccountId == owner, ct);
        if ((pref?.Revision ?? Guid.Empty) != revision) return "Settings changed. Reload and review again.";
        var recipient = await Recipient(owner,agent,ct);
        if (action is "save" or "test" or "resume")
        {
            if (!options.Dispatch || !options.Agents.Contains(agent)) return "Email alerts are paused.";
            if (string.IsNullOrEmpty(recipient) || reviewed != OwnerAlertOptions.Fingerprint(recipient))
                return "Review your verified account email again.";
        }
        switch (action)
        {
            case "save":
                var selected = OwnerAlertOptions.Types.Keys.Intersect(resources).ToArray();
                if (selected.Length == 0) return "Choose at least one incident type.";
                if (pref == null)
                {
                    pref = new() { AgentId=agent, AccountId=owner };
                    db.Add(pref);
                }
                pref.Resources = string.Join(',', selected);
                pref.RecipientHash = reviewed!;
                pref.Muted = false;
                break;
            case "unsubscribe" when pref != null:
                db.Remove(pref);
                break;
            case "mute" when pref != null:
                pref.Muted = true;
                break;
            case "resume" when pref != null && pref.RecipientHash == reviewed:
                pref.Muted = false;
                break;
            case "test" when pref is { Muted:false } && pref.RecipientHash == reviewed:
                var since = now.AddMinutes(-15);
                if (await db.Set<OwnerAlertDelivery>().AnyAsync(d => d.AccountId == owner && d.AgentId == agent &&
                    d.Resource == "test" && d.CreatedUtc > since,ct)) return "Wait 15 minutes between test emails.";
                // A concurrent test must win the same optimistic concurrency check.
                pref.LastTestUtc = now;
                db.Add(new OwnerAlertDelivery { Id=Guid.CreateVersion7(), AccountId=owner, AgentId=agent,
                    Revision=revision, Resource="test", CreatedUtc=now, DueUtc=now });
                break;
            default: return "Review your email and save your preferences first.";
        }
        if (action is not ("test" or "unsubscribe"))
        {
            pref!.ChangedUtc = now;
            pref.Revision = Guid.NewGuid();
        }
        await db.SaveChangesAsync(ct);
        return action switch
        {
            "test" => "Test queued. Check the latest status below.",
            "unsubscribe" => "Unsubscribed from this agent.",
            "mute" => "Alerts muted.",
            _ => "Email alerts enabled."
        };
    }
}
