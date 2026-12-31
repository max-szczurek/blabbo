using System.Text.Json;
using System.Threading.Channels;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class TurnMetricWriter(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<TurnMetricWriter> log) : BackgroundService, ITurnMetrics
{
    private readonly HashSet<Guid> agents = (config["Blabbo:Metrics:AgentIds"] ?? "").Split(',')
        .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();
    private readonly Guid? help = Guid.TryParse(config["Blabbo:Help:AgentId"], out var id) ? id : null;
    private readonly Channel<TurnMeasurement> queue = Channel.CreateBounded<TurnMeasurement>(1024);
    private long dropped;

    public bool Collect(Guid rootId) => agents.Contains(rootId);

    public void Submit(TurnMeasurement row)
    {
        if (!Collect(row.RootId)) return;
        if (row.RootId == help && row.Traffic == "visitor") row = row with { Traffic = "help" };
        if (!queue.Writer.TryWrite(row)) Interlocked.Increment(ref dropped);
    }

    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(Drain(ct), Expire(ct));

    public override async Task StopAsync(CancellationToken ct)
    {
        queue.Writer.TryComplete();
        // Let the final batch commit before cancelling the expiry loop.
        try { await drained.Task.WaitAsync(ct); }
        finally { await base.StopAsync(ct); }
    }

    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task Drain(CancellationToken ct)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(ct))
            {
                await Task.Delay(100, ct);
                var batch = new List<TurnMeasurement>(128);
                while (batch.Count < 128 && queue.Reader.TryRead(out var row)) batch.Add(row);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await WriteAsync(scope.ServiceProvider.GetRequiredService<BlabboDbContext>(), batch, ct);
                        break;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        log.LogWarning("Turn metrics batch attempt {Attempt} failed ({Kind})", attempt, ex.GetType().Name);
                        if (attempt == 3)
                        {
                            Interlocked.Add(ref dropped, batch.Count);
                            break;
                        }
                        await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
                    }
                }
                var lost = Interlocked.Exchange(ref dropped, 0);
                if (lost > 0) log.LogWarning("Turn metrics incomplete. Dropped {Count} samples", lost);
            }
        }
        finally { drained.TrySetResult(); }
    }

    public static Task WriteAsync(BlabboDbContext db, IEnumerable<TurnMeasurement> batch, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(batch.DistinctBy(r => r.RequestId));
        return db.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.WriteTurnMetrics @batch={json}", ct);
    }

    // Keep cleanup running when collection is switched off.
    private async Task Expire(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                while (await db.Database.ExecuteSqlRawAsync("""
                    DELETE TOP (500) dbo.TurnMetricReceipt WHERE StartedUtc < DATEADD(hour,-48,SYSUTCDATETIME());
                    DELETE TOP (500) dbo.TurnMetricDaily WHERE DateUtc < DATEADD(day,-89,CAST(SYSUTCDATETIME() AS date));
                    """, ct) >= 500)
                    await Task.Delay(100, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Turn metric expiry failed ({Kind})", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
