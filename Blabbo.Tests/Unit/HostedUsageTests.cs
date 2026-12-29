using Blabbo.Core.Runtime;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Models;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json.Nodes;

namespace Blabbo.Tests.Unit;

[TestClass]
public class HostedUsageTests
{
    private sealed class TraceSink : ITraceSink
    {
        public bool Enabled => true;
        public string Payload = "";
        public void Submit(TurnDiagnostic row) => Payload = row.Payload;
    }

    internal sealed class Access : IAnthropicCredentialService, IUsageService
    {
        public long Input, Output;
        public Task<bool> TryReserveTurnAsync(Guid account, Guid agent, int cap, CancellationToken ct) => Task.FromResult(true);
        public Task RecordRejectedAsync(Guid account, Guid agent, CancellationToken ct) => throw new NotSupportedException();
        public Task AddTokensAsync(Guid agent, long input, long output, int searches, int tools, CancellationToken ct)
        {
            Input += input;
            Output += output;
            return Task.CompletedTask;
        }
        public Task<ChatModelAccess?> GetChatModelAccessAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<ChatModelAccess?>(new("test-key", new(true, null, false, null,
                new Dictionary<ModelFamily, ResolvedModel>
                {
                    [ModelFamily.Sonnet] = new("requested", ModelFamily.Sonnet, "Test", 4096, false, false, false, null)
                })));
        public Task<CredentialView?> GetActiveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<SaveKeyResult> SaveKeyAsync(Guid id, string key, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public async Task<CatalogView> GetCatalogAsync(Guid id, bool refresh, CancellationToken ct) =>
            (await GetChatModelAccessAsync(id, ct))!.Catalog;
        public Task<string?> RevealActiveKeyAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> HasActiveKeyAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkInvalidAsync(Guid id, string code, CancellationToken ct) => throw new NotSupportedException();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HostOptInMetersEachRoundWithoutChangingAccounting(bool optIn)
    {
        using var db = new BlabboDbContext(new DbContextOptionsBuilder<BlabboDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var access = new Access();
        var calls = 0;
        var provider = new FakeClaudeGateway { Script = (_, _) => calls++ == 0
            ? FakeClaudeGateway.ToolUse("test-call") : FakeClaudeGateway.Text("Hello") };
        var clock = TimeProvider.System;
        var sink = new TraceSink();
        var service = new HostedExecutionService(provider, null!, access, new SkillService(db, clock),
            access, new(clock), clock, null!, NullLogger<HostedExecutionService>.Instance, sink);
        var events = new List<ExecutionEvent>();
        await service.RunAsync(new Agent { SystemPrompt = "Test" }, Guid.NewGuid(), Guid.NewGuid(),
            new HostedMcpTurn(null, Guid.NewGuid(), null, null), [new("user", "test")],
            (ev, _) => { events.Add(ev); return Task.CompletedTask; }, default, includeUsage: optIn);
        Assert.AreEqual("done", events[^1].Type);
        var streams = TraceReport.Read(sink.Payload)!.Streams;
        Assert.HasCount(2, streams);
        Assert.IsTrue(streams.All(s => s.Events > 0 && s.FirstEventMs <= s.LastEventMs));
        Assert.IsTrue(streams[1].TextChunks > 0 && streams[1].FirstTextMs <= streams[1].FirstFlushMs);
        Assert.DoesNotContain("Hello", sink.Payload);
        Assert.DoesNotContain("test-key", sink.Payload);
        Assert.IsEmpty(TraceReport.Read("{}")!.Streams);
        Assert.AreEqual(20L, access.Input);
        Assert.AreEqual(10L, access.Output);
        var receipts = events.Where(e => e.Type == "usage").Select(e => e.Usage!).ToArray();
        Assert.AreEqual(optIn ? 2 : 0, receipts.Length);
        if (optIn)
        {
            Assert.AreEqual(1, receipts[0].Round);
            Assert.AreEqual(2, receipts[1].Round);
            Assert.IsTrue(receipts.All(r => r.Complete && r.Model == "claude-fake"));
        }
    }

    [TestMethod]
    public void ReceiptUsesProviderModelFinalCountsAndBothCacheLifetimes()
    {
        var content = new StreamingContentAccumulator();
        content.Apply(JsonNode.Parse("""
            {"type":"message_start","message":{"model":"resolved","usage":{"input_tokens":100,"output_tokens":1,
              "cache_read_input_tokens":40,"cache_creation_input_tokens":30,
              "cache_creation":{"ephemeral_5m_input_tokens":20,"ephemeral_1h_input_tokens":10}}}}
            """)!.AsObject());
        Assert.IsFalse(content.Receipt(1, false).Complete);
        content.Apply(JsonNode.Parse("""
            {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":18}}
            """)!.AsObject());
        Assert.AreEqual(new ModelUsageReceipt(2, "resolved", 100, 18, 40, 20, 10, true, true) { Stop = "tool_use" }, content.Receipt(2, true));
    }

    [TestMethod]
    public void MissingCacheBreakdownNeverLooksFree()
    {
        var content = new StreamingContentAccumulator();
        content.Apply(JsonNode.Parse("""
            {"type":"message_start","message":{"model":"resolved","usage":{"input_tokens":1,"cache_creation_input_tokens":30}}}
            """)!.AsObject());
        content.Apply(JsonNode.Parse("""
            {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":12}}
            """)!.AsObject());
        Assert.IsFalse(content.Receipt(1, false).Complete);
    }
}
