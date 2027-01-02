using System.Text.Json;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

// One sequential consumer per application instance. Only queued work can be claimed.
// A lost heartbeat could mean a provider was already paid. Never requeue that work.
public sealed class SuiteWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<SuiteWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<SuiteQueue>().ProcessAsync(ct)) continue;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Suite worker stopped this attempt ({Reason})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(string.IsNullOrWhiteSpace(config["Blabbo:Suites:AgentIds"]) ? 60 : 5), ct);
        }
    }
}

public sealed class SuiteQueue(BlabboDbContext db, SavedSuites suites, SavedReplay replay, ILogger<SuiteQueue> log)
{
    private sealed class Stopped(string state) : Exception(state);

    public async Task<bool> ProcessAsync(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        var active = db.SuiteRuns.Where(r => r.Active);
        await active.Where(r => r.State == "Running" && r.UpdatedUtc < cutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, false).SetProperty(r => r.State, "Interrupted")
                .SetProperty(r => r.ProtectedClient, (string?)null), ct);
        var queued = active.Where(r => r.State == "Queued");
        var id = await queued.OrderBy(r => r.CreatedUtc).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (id == null || await queued.Where(r => r.Id == id).ExecuteUpdateAsync(s =>
            s.SetProperty(r => r.State, "Running").SetProperty(r => r.UpdatedUtc, DateTime.UtcNow), ct) != 1) return false;

        var run = await db.SuiteRuns.SingleAsync(r => r.Id == id, ct);
        string state;
        try
        {
            await ExecuteCasesAsync(run, ct);
            state = "Completed";
        }
        catch (Stopped ex) { state = ex.Message; }
        catch (Exception ex)
        {
            log.LogWarning("Suite {Run} interrupted ({Reason})", run.Id, ex.GetType().Name);
            state = "Interrupted";
        }
        await active.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, false)
            .SetProperty(r => r.State, r => r.CancelRequested ? "Cancelled" : state)
            .SetProperty(r => r.UpdatedUtc, DateTime.UtcNow).SetProperty(r => r.ProtectedClient, (string?)null),
            CancellationToken.None);
        return true;
    }

    private async Task ExecuteCasesAsync(SuiteRun run, CancellationToken ct)
    {
        if (run.CreatedUtc < DateTime.UtcNow.AddMinutes(-15)) throw new Stopped("Expired");
        var items = JsonSerializer.Deserialize<SuiteItem[]>(run.Progress)!;
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == run.AccountId, ct);
        var client = suites.ReadClient(run);
        var cases = db.RegressionCases.Where(t => t.AgentId == run.AgentId && t.AccountId == run.AccountId);
        async Task<Agent> CheckAsync(Guid key)
        {
            await db.Entry(run).ReloadAsync(ct);
            if (!run.Active || run.CancelRequested || !suites.Enabled(run.AccountId, run.AgentId)) throw new Stopped("Cancelled");
            if (await suites.TargetAsync(run.AccountId, run.AgentId, ct) is not { } current ||
                !await cases.AnyAsync(t => t.Id == key, ct) || run.Snapshot != await suites.FingerprintAsync(current, ct))
                throw new Stopped("Stale");
            if (client.Pricing != ComparisonPrice.Version || client.Model != await ComparisonPrice.ModelAsync(db, current, ct))
                throw new Stopped("Stale");
            return current;
        }

        async Task SaveAsync()
        {
            run.Progress = JsonSerializer.Serialize(items);
            run.UpdatedUtc = DateTime.UtcNow;
            // Rowversion fences a cancellation or timeout racing the checkpoint.
            await db.SaveChangesAsync(ct);
        }

        for (int i = 0; i < items.Length; i++)
        {
            var key = items[i].Id;
            var target = await CheckAsync(key);
            var row = await cases.SingleAsync(t => t.Id == key, ct);
            var test = replay.Read<ReplayDefinition>(row, row.ProtectedDefinition) ?? throw new Stopped("Unreadable test");
            var outcome = await replay.RunAsync(test, account, target, client.Origin, client.Ip, ct, async n =>
            {
                await CheckAsync(key);
                items[i] = items[i] with { Status = "Attempted", Started = n + 1 };
                await SaveAsync();
            }, client.Model);
            await CheckAsync(key);
            if (outcome.Result is not { } result) throw new Stopped("Interrupted");
            replay.SetResult(row, result with { Snapshot = run.Snapshot, UsageSummary = ComparisonPrice.Usage(result.Metrics) }, outcome.Answers);
            items[i] = items[i] with { Status = result.Status };
            await SaveAsync();
        }
    }
}
