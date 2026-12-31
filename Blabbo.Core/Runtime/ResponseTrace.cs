using System.Diagnostics;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;

namespace Blabbo.Core.Runtime;

public interface ITraceSink
{
    bool Enabled { get; }
    void Submit(TurnDiagnostic row);
    void SubmitKnowledge(TurnDiagnostic row, KnowledgeInspection inspection) => Submit(row);
}

// Per-attempt offsets from a monotonic clock. Never retain event payloads or headers.
public sealed class ModelStreamTiming
{
    private readonly long start = Stopwatch.GetTimestamp();
    internal long Now => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    public long? HeadersMs { get; set; }
    public long? FirstEventMs { get; set; }
    public long? FirstTextMs { get; set; }
    public long? FirstFlushMs { get; set; }
    public long? LastTextMs { get; set; }
    public long? LastEventMs { get; set; }
    public int Events { get; set; }
    public int TextChunks { get; set; }
}

public sealed record TraceStage(string Name, long Milliseconds);
public sealed record TraceCall(string Stage, string Model, int Input, int Output, int Read, int Write5m,
    int Write1h, bool Complete, string? Retry, string? Stop);

// This is also the copyable report. Keep free-form inputs, provider text, source
// identities, tool payloads and authenticated host identifiers out of this type.
public sealed class TraceReport
{
    public string Mode { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Outcome { get; set; } = "interrupted";
    public string Intent { get; set; } = "Chat";
    public string? SearchIssue { get; set; }
    public int Prior { get; set; }
    public int Included { get; set; }
    public int Clipped { get; set; }
    public int Searches { get; set; }
    public int Hits { get; set; }
    public int Selected { get; set; }
    public int EvidenceChars { get; set; }
    public int Sources { get; set; }
    public int[] SourceVersions { get; set; } = [];
    public int? ModelHistoryMessages { get; set; }
    public int Citations { get; set; }
    public int? PreviousWords { get; set; }
    public int? Words { get; set; }
    public int Tools { get; set; }
    public int ToolErrors { get; set; }
    public long? FirstTextMs { get; set; }
    public long TotalMs { get; set; }
    public List<ModelStreamTiming> Streams { get; set; } = [];
    public List<TraceStage> Stages { get; set; } = [];
    public List<TraceCall> Calls { get; set; } = [];
    public static TraceReport? Read(string json)
    {
        try { return JsonSerializer.Deserialize<TraceReport>(json); }
        catch (JsonException) { return null; }
    }
}

internal sealed class ResponseTrace(ITraceSink? sink, Agent agent, Guid id, string mode,
    Guid? conversation = null, Guid? turn = null)
{
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly DateTime started = DateTime.UtcNow;
    private long last;
    private string stage = "Prepare";
    private int errors;
    internal string? Retry;
    internal KnowledgeInspection? Inspection;
    internal bool CaptureDetails => sink?.Enabled == true;
    internal bool CaptureQuery;
    internal TraceReport Data { get; } = new() { Mode = mode, Revision = Convert.ToHexString(agent.ConcurrencyStamp) };

    internal void Stage(string name)
    {
        var now = timer.ElapsedMilliseconds;
        if (Data.Stages.Count < 48) Data.Stages.Add(new(stage, now - last));
        last = now;
        stage = name;
    }

    internal void Record(ModelUsageReceipt r)
    {
        // Only retain provider catalog IDs, never arbitrary response metadata.
        var model = r.Model is { Length: <= 80 } m && m.StartsWith("claude-", StringComparison.Ordinal)
            && m.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') ? m : "Unknown";
        Data.Calls.Add(new(stage, model, r.Input, r.Output, r.Read, r.Write5m, r.Write1h, r.Complete,
            r.Retried ? Retry ?? (stage == "Resolve follow-up" ? "Invalid classification" : "Model unavailable") : null, r.Stop));
        Retry = null;
    }

    internal void FirstText() => Data.FirstTextMs ??= timer.ElapsedMilliseconds;
    internal void ToolError() => Interlocked.Increment(ref errors);
    internal void Outcome(string value) => Data.Outcome = value;
    internal void Knowledge(KnowledgeReply reply)
    {
        Data.Words = Exchange.WordCount(reply.Text);
        if (Inspection != null)
        {
            Inspection.InvalidCitations = reply.InvalidCitations;
            if (reply.Sources.All(s => s.KnowledgeSourceId.HasValue))
                Inspection.Cited = reply.Sources.Select(s => s.KnowledgeSourceId!.Value).Distinct().ToArray();
        }
        Outcome(KnowledgeResponseService.ResultCode(reply, Data));
        Stage("Save and deliver");
    }

    internal void Finish(int tools, bool persist = true)
    {
        try
        {
            Stage("Finished");
            Data.TotalMs = last;
            Data.Tools = tools;
            Data.ToolErrors = errors;
            if (!persist || sink?.Enabled != true) return;
            var row = new TurnDiagnostic { Id = id, AgentId = agent.DraftOfId ?? agent.Id,
                AccountId = agent.AccountId, ConversationId = conversation, TurnId = turn,
                CreatedUtc = started, Payload = JsonSerializer.Serialize(Data) };
            if (Inspection == null) sink.Submit(row);
            else sink.SubmitKnowledge(row, Inspection);
        }
        catch (Exception) { /* Instrumentation must never break turn completion. */ }
    }
}
