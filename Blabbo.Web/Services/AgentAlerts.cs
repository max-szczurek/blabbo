using System.Threading.Channels;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class AgentAlerts(IConfiguration config, ILogger<AgentAlerts> logger, TimeProvider clock)
    : BackgroundService, IAgentSignals
{
    public sealed record Signal(Guid Agent, string Resource, long Value, long Capacity, int Level, DateTimeOffset Utc);
    private readonly Channel<Signal> pending = Channel.CreateBounded<Signal>(1024);
    private readonly Dictionary<(Guid,string,int),DateTimeOffset> sent = new();
    public static int Level(long value,long capacity,int warning) =>
        capacity<=0 ? 0 : value>=capacity ? 100 : value*100m>=capacity*(decimal)warning ? warning : 0;

    public void Report(Guid agent,string resource,long value,long capacity,int warning)
    {
        var level=Level(value,capacity,warning);
        if (level==0) return;
        var now=clock.GetUtcNow();
        lock (sent)
        {
            var key=(agent,resource,level);
            if (sent.TryGetValue(key,out var until) && until>now) return;
            foreach (var expired in sent.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray()) sent.Remove(expired);
            if (!pending.Writer.TryWrite(new(agent,resource,value,capacity,level,now)))
            {
                logger.LogWarning("Agent alert queue full");
                return;
            }
            sent[key]=now.AddMinutes(Math.Clamp(config.GetValue("AgentAlerts:CooldownMinutes",60),1,1440));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var http=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false}) {Timeout=TimeSpan.FromSeconds(8)};
        await foreach (var signal in pending.Reader.ReadAllAsync(ct))
        {
            logger.LogWarning("Agent {Agent} {Resource} reached {Level}% ({Value}/{Capacity})",
                signal.Agent,signal.Resource,signal.Level,signal.Value,signal.Capacity);
            if (!Uri.TryCreate(config["AgentAlerts:Webhook"],UriKind.Absolute,out var uri) || uri.Scheme!="https") continue;
            for (int attempt=1;attempt<=3;attempt++)
            {
                try
                {
                    using var response=await http.PostAsJsonAsync(uri,signal,ct);
                    if (response.IsSuccessStatusCode) break;
                }
                catch(Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                if (attempt==3) logger.LogWarning("Agent notification delivery failed for {Agent}",signal.Agent);
                else await Task.Delay(TimeSpan.FromSeconds(attempt),ct);
            }
        }
    }
}

public sealed class DailyAgentMonitor(IServiceScopeFactory scopes, IAgentSignals alerts, TimeProvider clock,
    ILogger<DailyAgentMonitor> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1),clock);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope=scopes.CreateAsyncScope();
                var db=scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                var day=DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                var rows=from u in db.UsageDailies.AsNoTracking()
                         join a in db.Agents on u.AgentId equals a.Id
                         where u.DateUtc==day && a.AccountId==u.AccountId
                         select new { a.Id,a.LimitsJson,u.Turns,u.InputTokens,u.OutputTokens,u.RejectedRequests };
                await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
                {
                    var limits=AgentLimits.FromJson(row.LimitsJson);
                    alerts.Report(row.Id,"daily-turns",row.Turns,limits.TurnsPerDay,limits.WarnAt);
                    alerts.Report(row.Id,"daily-tokens",row.InputTokens+row.OutputTokens,limits.TokenWarningBudget,limits.WarnAt);
                    alerts.Report(row.Id,"daily-rejections",row.RejectedRequests,1,100);
                }
            }
            catch(Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Agent usage scan failed ({Kind})",e.GetType().Name);
            }
        }
    }
}
