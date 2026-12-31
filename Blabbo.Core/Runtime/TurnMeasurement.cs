using System.Diagnostics;
using Blabbo.Core.Data;

namespace Blabbo.Core.Runtime;

// Only server-owned dimensions and counters cross the background writer boundary.
public sealed record TurnMeasurement(Guid RequestId, Guid AccountId, Guid RootId, Guid AgentId,
    string Revision, DateTime StartedUtc, DateTime DateUtc, string Surface, string Traffic,
    string Outcome, int Accepted, int QuotaRejected, int Calls, int Retries, long InputTokens,
    long OutputTokens, int FirstBucket, int TotalBucket);

public interface ITurnMetrics
{
    bool Collect(Guid rootId);
    void Submit(TurnMeasurement measurement);
}

public sealed class TurnSample
{
    private readonly ITurnMetrics sink;
    private readonly TimeProvider clock;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private TurnMeasurement value;
    private int finished;

    private TurnSample(ITurnMetrics sink, TimeProvider clock, Agent agent, string surface, string traffic)
    {
        this.sink = sink;
        this.clock = clock;
        var now = clock.GetUtcNow().UtcDateTime;
        value = new(Guid.CreateVersion7(), agent.AccountId, agent.DraftOfId ?? agent.Id, agent.Id,
            Convert.ToHexString(agent.ConcurrencyStamp), now, now.Date, surface, traffic,
            "interrupted", 0, 0, 0, 0, 0, 0, -1, -1);
    }

    public static TurnSample? Start(ITurnMetrics? sink, TimeProvider clock, Agent agent, string surface, string traffic)
    {
        try { return sink?.Collect(agent.DraftOfId ?? agent.Id) == true ? new(sink, clock, agent, surface, traffic) : null; }
        catch (Exception) { return null; }
    }

    internal static TurnSample? ForChat(ITurnMetrics? sink, TimeProvider clock, TurnRequest r, bool resume) =>
        Start(sink, clock, r.Agent, r.HostedKnowledge != null ? "managed" : "widget",
            resume ? "continuation" : r.Replay != null ? "regression" :
            r.KnowledgeTest ? r.Session.Mode == "Preview" ? "draft-test" : "published-test" :
            r.Session.Mode == "Preview" ? "preview" : "visitor");

    public void Reserving() => value = value with { DateUtc = clock.GetUtcNow().UtcDateTime.Date };
    public void Accepted() => value = value with { Accepted = 1 };
    internal void QuotaRejected() => value = value with { QuotaRejected = 1 };
    public void FirstText()
    {
        if (value.FirstBucket < 0) value = value with { FirstBucket = Bucket(elapsed.ElapsedMilliseconds) };
    }

    // Upper bounds in milliseconds. Zero denotes overflow and -1 means no text.
    internal static int Bucket(long ms) => ms switch
    {
        <= 100 => 100, <= 250 => 250, <= 500 => 500, <= 1000 => 1000, <= 2000 => 2000,
        <= 4000 => 4000, <= 8000 => 8000, <= 15000 => 15000, <= 30000 => 30000,
        <= 60000 => 60000, <= 120000 => 120000, _ => 0
    };

    internal void Finish(TraceReport report, TurnUsage meter) =>
        Finish(report.Outcome, meter.Input, meter.Output, report.Calls.Count, report.Calls.Count(c => c.Retry != null));

    public void Finish(string outcome, long input = 0, long output = 0, int calls = 0, int retries = 0)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        try
        {
            sink.Submit(value with { Outcome = outcome, InputTokens = input, OutputTokens = output,
                Calls = calls, Retries = retries, TotalBucket = Bucket(elapsed.ElapsedMilliseconds) });
        }
        catch (Exception) { /* Metrics cannot change the response or quota. */ }
    }
}
