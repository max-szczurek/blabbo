using System.Threading.Channels;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class DiagnosticWriter(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<DiagnosticWriter> log) : BackgroundService, ITraceSink
{
    private readonly Channel<TurnDiagnostic> queue = Channel.CreateBounded<TurnDiagnostic>(512);
    public bool Enabled { get; } = config.GetValue("Blabbo:Diagnostics:Enabled", true);
    public int Days { get; } = Math.Clamp(config.GetValue("Blabbo:Diagnostics:RetentionDays", 30), 1, 30);

    public void Submit(TurnDiagnostic row)
    {
        if (Enabled && !queue.Writer.TryWrite(row))
            log.LogWarning("Diagnostic queue full. Dropped trace {Id}", row.Id);
    }

    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(Write(ct), Expire(ct));

    private async Task Write(CancellationToken ct)
    {
        await foreach (var row in queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                db.TurnDiagnostics.Add(row);
                for (var count = 1; count < 32 && queue.Reader.TryRead(out var next); count++)
                    db.TurnDiagnostics.Add(next);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Diagnostic write failed ({Kind})", ex.GetType().Name);
            }
        }
    }

    private async Task Expire(CancellationToken ct)
    {
        using var tick = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                var cutoff = DateTime.UtcNow.AddDays(-Days);
                while (await db.TurnDiagnostics.Where(x => x.CreatedUtc < cutoff).Take(500).ExecuteDeleteAsync(ct) == 500)
                    await Task.Delay(100, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Diagnostic expiry failed ({Kind})", ex.GetType().Name);
            }
        } while (await tick.WaitForNextTickAsync(ct));
    }
}
