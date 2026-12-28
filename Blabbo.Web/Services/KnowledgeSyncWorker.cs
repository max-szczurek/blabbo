using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class KnowledgeSyncWorker(IServiceScopeFactory scopes, KnowledgeOptions options, TimeProvider time,
    ILogger<KnowledgeSyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Configured || options.PilotAccounts.Length == 0) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                await AdvanceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "The knowledge sync queue could not be checked.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task AdvanceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var lookup = scopes.CreateAsyncScope();
        var db = lookup.ServiceProvider.GetRequiredService<BlabboDbContext>();
        var due = await db.KnowledgeLibraries.AsNoTracking()
            .Where(l => options.PilotAccounts.Contains(l.AccountId)
                && db.Accounts.Any(a => a.Id == l.AccountId && a.Status == "Active")
                && (l.LeaseUntilUtc == null || l.LeaseUntilUtc <= now)
                && (l.NextSyncCheckUtc == null || l.NextSyncCheckUtc <= now)
                && (l.State == "Syncing" || l.State == "Deleting" || (l.State == "New" || l.State == "Failed")
                    && l.Sources.Any(s => s.SyncQueued && (s.Kind == KnowledgeSource.Website || s.DocumentState == "Stored" || s.DocumentState == "Removing"))))
            .OrderBy(l => l.NextSyncCheckUtc)
            .Select(l => new { l.AccountId, l.Id }).ToListAsync(ct);
        foreach (var next in due)
        {
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                var libraries = scope.ServiceProvider.GetRequiredService<KnowledgeLibraries>();
                await libraries.AdvancePendingSyncAsync(next.AccountId, next.Id, ct);
            }
            catch (Exception ex) when (ex is KnowledgeInputException or KeyNotFoundException)
            {
                // The owner or another worker can change a library after it is selected.
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "A knowledge library sync could not advance.");
            }
        }
    }
}
