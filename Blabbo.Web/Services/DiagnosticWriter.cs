using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Blabbo.Core.Knowledge;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class DiagnosticWriter(IDataProtectionProvider protection, IServiceScopeFactory scopes, IConfiguration config,
    ILogger<DiagnosticWriter> log) : BackgroundService, ITraceSink
{
    private readonly Channel<TurnDiagnostic> queue = Channel.CreateBounded<TurnDiagnostic>(512);
    public bool Enabled { get; } = config.GetValue("Blabbo:Diagnostics:Enabled", true);
    public int Days { get; } = Math.Clamp(config.GetValue("Blabbo:Diagnostics:RetentionDays", 30), 1, 30);

    private IDataProtector Protector(TurnDiagnostic row) => protection.CreateProtector(
        "Blabbo.KnowledgeInspection.v1", $"{row.AccountId}/{row.AgentId}/{row.ConversationId}/{row.TurnId}/{row.Id}");

    public void SubmitKnowledge(TurnDiagnostic row, KnowledgeInspection inspection)
    {
        if (!config.GetValue("Blabbo:Analytics:SourcePerformance", true) || !config.GetValue("Blabbo:Analytics:Enabled", true))
        {
            inspection.Retrieved = inspection.Selected = null;
            inspection.Cited = null;
        }
        try { row.ProtectedKnowledge = Protector(row).Protect(JsonSerializer.Serialize(inspection)); }
        catch (Exception) { log.LogWarning("Skipped knowledge detail for trace {Id}", row.Id); }
        Submit(row);
    }

    public KnowledgeInspection? Open(TurnDiagnostic row)
    {
        if (row.ProtectedKnowledge == null) return null;
        try { return JsonSerializer.Deserialize<KnowledgeInspection>(Protector(row).Unprotect(row.ProtectedKnowledge)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        { return null; }
    }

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
                var now = DateTime.UtcNow;
                while (await db.HelpThreads.Where(t => t.ExpiresUtc <= now).Take(250).ExecuteDeleteAsync(ct) == 250)
                    await Task.Delay(100, ct);
                while (await db.RegressionCases.Where(t => t.EvidenceExpiresUtc <= now)
                    .OrderBy(t => t.EvidenceExpiresUtc).Take(100).ExecuteUpdateAsync(u => u
                        .SetProperty(t => t.ProtectedEvidence, (string?)null)
                        .SetProperty(t => t.EvidenceExpiresUtc, (DateTime?)null), ct) == 100)
                    await Task.Delay(100, ct);
                if (db.Database.IsSqlServer())
                    await db.Database.ExecuteSqlRawAsync("DELETE FROM dbo.ComparisonReceipt WHERE CreatedUtc < DATEADD(day, -1, SYSUTCDATETIME())", ct);
                var cutoff = now.AddDays(-Days);
                while (await db.SuiteRuns.Where(x => !x.Active && x.UpdatedUtc < cutoff).OrderBy(x => x.UpdatedUtc).Take(500).ExecuteDeleteAsync(ct) == 500)
                    await Task.Delay(100, ct);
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
