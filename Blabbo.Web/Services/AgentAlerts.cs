using System.Text.Json;
using System.Threading.Channels;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

public sealed class AgentAlerts(IConfiguration config, ILogger<AgentAlerts> logger, TimeProvider clock,
    IServiceScopeFactory scopes) : BackgroundService, IAgentSignals
{
    public sealed record Signal(Guid Agent, string Resource, long Value, long Capacity, int Level, DateTimeOffset Utc);
    private readonly Channel<Signal> pending = Channel.CreateBounded<Signal>(4096);
    private readonly Channel<Signal> delivery = Channel.CreateBounded<Signal>(1024);
    public static int Level(long value,long capacity,int warning) =>
        capacity<=0 ? 0 : value>=capacity ? 100 : value*100m>=capacity*(decimal)warning ? warning : 0;

    private int Setting(string key, int fallback, int max) =>
        int.TryParse(config["AgentAlerts:"+key],out var n) ? Math.Clamp(n,1,max) : fallback;
    public TimeSpan QuietPeriod => TimeSpan.FromMinutes(Setting("RecoveryMinutes",5,1440));

    private readonly HashSet<Guid> pilots = (config["AgentAlerts:ExpandedAgentIds"] ?? "").Split(',')
        .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();

    public void ReportExpanded(Guid agent, string resource, long value, long capacity, int warning)
    {
        if (pilots.Contains(agent)) Report(agent, resource, value, capacity, warning);
    }

    public void Report(Guid agent,string resource,long value,long capacity,int warning)
    {
        if (resource=="rejection-burst")
            logger.LogInformation("Blabbo rejected turn for agent {Agent}",agent);
        var level=Level(value,capacity,warning);
        if (level==0) return;
        Queue(new(agent,resource,value,capacity,level,clock.GetUtcNow()));
    }

    public void CheckRecovery(Guid agent) =>
        Queue(new(agent,"provider-busy",0,1,0,clock.GetUtcNow()));

    private void Queue(Signal signal)
    {
        if (!pending.Writer.TryWrite(signal)) logger.LogWarning("Agent alert queue full");
    }

    // The daily high-water mark resets at midnight UTC. Incident signals
    // instead use the actual time of the most recent event, even across midnight.
    public Signal? Observe(AgentAlertState state, Signal signal)
    {
        var now=signal.Utc.UtcDateTime;
        if (now<state.LastUtc && signal.Resource!="rejection-burst") return null;
        var previous=state.Level;
        if (signal.Resource=="provider-busy")
        {
            if (signal.Level==0)
            {
                if (previous==0 || now-state.LastUtc<QuietPeriod) return null;
                state.Level=0;
                return signal;
            }
            state.LastUtc=now;
            state.Level=100;
            return previous==0 ? signal : null;
        }
        if (signal.Resource=="rejection-burst")
        {
            var threshold=Setting("RejectionThreshold",5,10000);
            // Concurrent requests and replica retries can arrive out of timestamp order.
            var latest=now>state.LastUtc ? now : state.LastUtc;
            var cutoff=latest.AddMinutes(-Setting("RejectionWindowMinutes",5,1440));
            if (now<=cutoff) return null;
            var events=JsonSerializer.Deserialize<List<DateTime>>(state.Events)!;
            events.RemoveAll(t=>t<=cutoff);
            var crossing=events.Count<threshold;
            events.Add(now);
            if (latest!=now) events.Sort();
            if (events.Count>threshold) events.RemoveRange(0,events.Count-threshold);
            state.Events=JsonSerializer.Serialize(events);
            state.LastUtc=latest;
            state.Level=events.Count>=threshold ? 100 : 0;
            return crossing && state.Level==100 ? signal with { Value=events.Count, Capacity=threshold } : null;
        }
        var daily=signal.Resource is "daily-turns" or "daily-tokens";
        if (daily ? state.LastUtc.Date!=now.Date : now-state.LastUtc>=TimeSpan.FromHours(1)) previous=0;
        if (!daily) state.LastUtc=now;
        if (signal.Level<=previous) return null;
        state.LastUtc=now;
        state.Level=signal.Level;
        return signal;
    }

    // Advance history in the same transaction as the revision fence. A daily
    // scanner reading the same counter again is not another occurrence.
    private static bool Track(BlabboDbContext db, Dictionary<Guid,AgentIncident> active, Guid owner,
        AgentAlertState state, Signal signal, Signal? transition)
    {
        var now = signal.Utc.UtcDateTime;
        var current = state.IncidentId is Guid id ? active.GetValueOrDefault(id) : null;
        if (current != null && (current.AccountId != owner || current.AgentId != signal.Agent ||
            current.Resource != signal.Resource)) return false;
        if (transition is { Level: 0 })
        {
            if (current == null) return false;
            current.RecoveredUtc = now;
            state.IncidentId = null;
            return true;
        }
        if (transition != null)
        {
            var burst = signal.Resource == "rejection-burst";
            var incident = new AgentIncident
            {
                AccountId = owner, AgentId = signal.Agent, Resource = signal.Resource,
                Level = transition.Level, Capacity = transition.Capacity, Peak = transition.Value,
                FirstUtc = burst ? JsonSerializer.Deserialize<DateTime[]>(state.Events)!.Min() : now,
                LastUtc = state.LastUtc, Occurrences = burst ? transition.Value : 1
            };
            db.Add(incident);
            active.Add(incident.Id, incident);
            state.IncidentId = incident.Id;
            return true;
        }
        if (current == null || signal.Level == 0 || state.Level == 0 ||
            signal.Resource is "daily-turns" or "daily-tokens") return false;
        current.LastUtc = state.LastUtc;
        current.Peak = Math.Max(current.Peak, signal.Value);
        current.Occurrences++;
        return true;
    }

    // Persist before emitting. A competing worker losing a revision race must
    // re-read the winner's state and re-evaluate this batch.
    public async Task<List<Signal>> Record(IReadOnlyList<Signal> batch,CancellationToken ct)
    {
        for (int attempt=0;;attempt++)
        {
            await using var scope=scopes.CreateAsyncScope();
            var db=scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
            var ids=batch.Select(x=>x.Agent).Distinct().ToArray();
            var states=await db.Set<AgentAlertState>().Where(x=>ids.Contains(x.AgentId))
                .ToDictionaryAsync(x=>(x.AgentId,x.Resource),ct);
            var selected = ids.Where(pilots.Contains).ToArray();
            var owners = new Dictionary<Guid, Guid>();
            var active = new Dictionary<Guid, AgentIncident>();
            if (selected.Length > 0)
            {
                owners = await db.Agents.AsNoTracking().Where(a => selected.Contains(a.Id) && a.DeletedUtc == null)
                    .ToDictionaryAsync(a => a.Id, a => a.AccountId, ct);
                var open = states.Values.Where(s => owners.ContainsKey(s.AgentId) && s.IncidentId.HasValue)
                    .Select(s => s.IncidentId!.Value).ToArray();
                if (open.Length > 0)
                    active = await db.Set<AgentIncident>().Where(i => open.Contains(i.Id) && selected.Contains(i.AgentId))
                        .ToDictionaryAsync(i => i.Id, ct);
            }
            var emitted=new List<Signal>();
            foreach (var signal in batch)
            {
                var key=(signal.Agent,signal.Resource);
                if (!states.TryGetValue(key,out var state))
                {
                    if (signal.Level==0) continue;
                    state=new() { AgentId=signal.Agent,Resource=signal.Resource };
                    db.Add(state);
                    states.Add(key,state);
                }
                var before=(state.Level,state.LastUtc,state.Events);
                var notification = Observe(state,signal);
                if (notification != null) emitted.Add(notification);
                var changed = before != (state.Level,state.LastUtc,state.Events);
                var tracked = owners.TryGetValue(signal.Agent, out var account) &&
                    (signal.Resource == "rejection-burst" ? changed : signal.Utc.UtcDateTime >= before.LastUtc) &&
                    Track(db, active, account, state, signal, notification);
                if (changed || tracked) state.Revision=Guid.NewGuid();
            }
            try
            {
                await db.SaveChangesAsync(ct);
                return emitted;
            }
            catch (DbUpdateException) when (attempt<2) { }
        }
    }

    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(Process(ct),Deliver(ct));

    private async Task Process(CancellationToken ct)
    {
        while (await pending.Reader.WaitToReadAsync(ct))
        {
            var batch=new List<Signal>();
            while (batch.Count<256 && pending.Reader.TryRead(out var signal)) batch.Add(signal);
            try
            {
                foreach (var alert in await Record(batch,ct))
                {
                    if (alert.Level==0)
                        logger.LogInformation("Agent {Agent} {Resource} recovered",alert.Agent,alert.Resource);
                    else
                        logger.LogWarning("Agent {Agent} {Resource} reached {Level}% ({Value}/{Capacity})",
                            alert.Agent,alert.Resource,alert.Level,alert.Value,alert.Capacity);
                    if (!delivery.Writer.TryWrite(alert)) logger.LogWarning("Agent alert queue full");
                }
            }
            catch(Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Agent notification delivery failed during persistence ({Kind})",e.GetType().Name);
            }
        }
    }

    private async Task Deliver(CancellationToken ct)
    {
        using var http=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false}) {Timeout=TimeSpan.FromSeconds(8)};
        await foreach (var signal in delivery.Reader.ReadAllAsync(ct))
        {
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

public sealed class DailyAgentMonitor(IServiceScopeFactory scopes, AgentAlerts alerts, TimeProvider clock,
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
                         where u.DateUtc==day && a.AccountId==u.AccountId && a.DeletedUtc==null
                         select new { a.Id,a.LimitsJson,u.Turns,u.InputTokens,u.OutputTokens };
                await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
                {
                    var limits=AgentLimits.FromJson(row.LimitsJson);
                    alerts.Report(row.Id,"daily-turns",row.Turns,limits.TurnsPerDay,limits.WarnAt);
                    alerts.Report(row.Id,"daily-tokens",row.InputTokens+row.OutputTokens,limits.TokenWarningBudget,limits.WarnAt);
                }
                var expiry = clock.GetUtcNow().UtcDateTime.AddDays(-30);
                await db.Set<AgentIncident>().Where(i => i.LastUtc < expiry).Take(500).ExecuteDeleteAsync(ct);
                var cutoff=clock.GetUtcNow().UtcDateTime-alerts.QuietPeriod;
                var incidents=db.Set<AgentAlertState>().AsNoTracking()
                    .Where(x=>x.Resource=="provider-busy" && x.Level>0 && x.LastUtc<=cutoff)
                    .Select(x=>x.AgentId);
                await foreach(var id in incidents.AsAsyncEnumerable().WithCancellation(ct))
                {
                    alerts.CheckRecovery(id);
                }
            }
            catch(Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Agent usage scan failed ({Kind})",e.GetType().Name);
            }
        }
    }
}
