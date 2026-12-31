using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

// Poll the committed incident log. Email delivery never participates in the
// transaction that advances operator notifications or quota accounting.
public sealed class OwnerAlertQueue(BlabboDbContext db, OwnerAlerts alerts, OwnerAlertOptions options,
    TimeProvider clock, IAccountEmail mail)
{
    public async Task ProcessAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var deliveries = db.Set<OwnerAlertDelivery>();
        if (!options.Dispatch || options.Agents.Length == 0) return;

        // One durable row per incident. A retry after a concurrent insert
        // sees the winning row. Only inspect the last day after a pause.
        var cutoff = now.AddDays(-1);
        var candidates = await (from p in db.Set<OwnerAlertPreference>().AsNoTracking()
            join i in db.Set<AgentIncident>().AsNoTracking() on new {p.AgentId,p.AccountId} equals new {i.AgentId,i.AccountId}
            join a in db.Agents on i.AgentId equals a.Id
            where !p.Muted && a.DeletedUtc == null && a.AccountId == p.AccountId &&
                options.Agents.Contains(i.AgentId) && i.FirstUtc > p.ChangedUtc && i.FirstUtc >= cutoff &&
                i.RecoveredUtc == null && ("," + p.Resources + ",").Contains("," + i.Resource + ",") &&
                !deliveries.Any(d => d.Id == i.Id)
            orderby i.FirstUtc,i.Id
            select new { i.Id, i.Resource, i.AccountId, i.AgentId, i.Level, p.Revision }).Take(50).ToListAsync(ct);

        foreach (var i in candidates)
        {
            if (!OwnerAlertOptions.Types.ContainsKey(i.Resource)) continue;
            var since = now.AddHours(-1);
            var recent = await deliveries.AnyAsync(d => d.AgentId == i.AgentId && d.AccountId == i.AccountId &&
                d.Resource == i.Resource && d.Level >= i.Level && d.CreatedUtc > since && d.Status != "Cooldown",ct);
            db.Add(new OwnerAlertDelivery { Id=i.Id, AgentId=i.AgentId, AccountId=i.AccountId,
                Revision=i.Revision, Resource=i.Resource, Level=i.Level, CreatedUtc=now, DueUtc=now,
                Status=recent ? "Cooldown" : "Queued" });
            await db.SaveChangesAsync(ct);
        }
        // A crash during provider submission has an ambiguous outcome. Do not send it twice.
        await deliveries.Where(d => d.Status == "Sending" && d.DueUtc <= now)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status,"Unknown"),ct);
        var due = await deliveries.Where(d => d.Status == "Queued" && d.DueUtc <= now)
            .OrderBy(d => d.DueUtc).Take(20).ToListAsync(ct);
        foreach (var row in due)
        {
            if (!options.Dispatch) return;
            row.Status = "Sending";
            row.DueUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
            row.Attempts++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.Entry(row).State = EntityState.Detached; continue; }
            await DeliverAsync(row,ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task DeliverAsync(OwnerAlertDelivery row, CancellationToken ct)
    {
        row.Status = "Cancelled";
        var test = row.Resource == "test";
        if (!options.Agents.Contains(row.AgentId) || row.CreatedUtc < clock.GetUtcNow().UtcDateTime.AddDays(-1)) return;
        var email = await alerts.Recipient(row.AccountId,row.AgentId,ct);
        if (string.IsNullOrEmpty(email)) return;
        var pref = await db.Set<OwnerAlertPreference>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.AgentId == row.AgentId && p.AccountId == row.AccountId && p.Revision == row.Revision && !p.Muted,ct);
        if (pref == null || pref.RecipientHash != OwnerAlertOptions.Fingerprint(email) ||
            !test && !pref.Resources.Split(',').Contains(row.Resource)) return;
        var message = row.Resource switch
        {
            "test" => "This is a test of your Blabbo agent alerts.",
            "provider-busy" => "The model provider reported it was busy.",
            "rejection-burst" => "Blabbo recorded repeated rejected requests.",
            _ => $"{OwnerAlertOptions.Types[row.Resource]} reached the {row.Level}% threshold."
        };
        message += " Open Analytics to review this agent, mute alerts or unsubscribe.";
        var result = await mail.SubmitAsync(email, test ? "Blabbo test alert" : "Blabbo capacity alert",
            message,$"/Agents/Analytics/{row.AgentId}", "Review analytics",ct);
        row.Status = result switch
        {
            EmailSubmission.Accepted => "Accepted",
            EmailSubmission.Unknown => "Unknown",
            EmailSubmission.Retry when row.Attempts < 3 => "Queued",
            _ => "Failed"
        };
        if (row.Status == "Queued") row.DueUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(row.Attempts == 1 ? 2 : 10);
    }
}

public sealed class OwnerAlertWorker(IServiceScopeFactory scopes, ILogger<OwnerAlertWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var nextCleanup = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var now = DateTime.UtcNow;
                if (now >= nextCleanup)
                {
                    var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                    var expiry = now.AddDays(-30);
                    await db.Set<OwnerAlertDelivery>().Where(d => d.CreatedUtc < expiry).Take(500).ExecuteDeleteAsync(ct);
                    nextCleanup = now.AddHours(1);
                }
                await scope.ServiceProvider.GetRequiredService<OwnerAlertQueue>().ProcessAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Owner alert processing will retry ({Kind})",ex.GetType().Name);
            }
        }
    }
}
