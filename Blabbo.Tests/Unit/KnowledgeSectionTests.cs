using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Unit;

[TestClass]
public class KnowledgeSectionTests
{
    private static readonly KnowledgeHit[] Hits = [
        new("First passage", "https://example.org/manual"), new("Second passage", "", Guid.NewGuid(), "tips.md")
    ];

    private static IEnumerable<JsonObject> Block(int index, string text, params int[] citations)
    {
        yield return new JsonObject { ["type"] = "content_block_start", ["index"] = index,
            ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = "" } };
        yield return new JsonObject { ["type"] = "content_block_delta", ["index"] = index,
            ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = text } };
        foreach (var doc in citations)
            yield return new JsonObject { ["type"] = "content_block_delta", ["index"] = index,
                ["delta"] = new JsonObject { ["type"] = "citations_delta", ["citation"] = new JsonObject
                    { ["type"] = "content_block_location", ["document_index"] = doc,
                      ["start_block_index"] = 0, ["end_block_index"] = 1 } } };
        yield return new JsonObject { ["type"] = "content_block_stop", ["index"] = index };
    }

    private static async IAsyncEnumerable<JsonObject> Stream(IEnumerable<JsonObject> blocks, string stop = "end_turn")
    {
        foreach (var block in blocks) yield return block;
        yield return new JsonObject { ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = stop } };
        yield return FakeClaudeGateway.Ev("""{"type":"message_stop"}""");
        await Task.CompletedTask;
    }

    private static Task<KnowledgeReply> Read(IAsyncEnumerable<JsonObject> stream, Action<string, int>? section,
        Func<CancellationToken, Task<bool>>? current = null, CancellationToken ct = default) =>
        KnowledgeResponseService.ReadAnswerAsync(stream, Hits, new([], 0, 0, 0), true,
            current ?? (_ => Task.FromResult(true)), section, ct);

    [TestMethod]
    public async Task EmitsOnlyClosedCitedSectionsWhileLaterGenerationIsBlocked()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var early = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new List<(string Text, int Count)>();
        var checks = 0;
        async IAsyncEnumerable<JsonObject> Gated()
        {
            foreach (var part in Block(0, "First.", 0, 0))
            {
                Assert.IsEmpty(output);
                yield return part;
            }
            await release.Task;
            await foreach (var part in Stream(Block(1, "\nSecond.", 1))) yield return part;
        }
        var pending = Read(Gated(), (text, count) => { output.Add((text, count)); early.TrySetResult(); },
            _ => { checks++; return Task.FromResult(true); });
        try
        {
            await early.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(pending.IsCompleted);
            Assert.AreEqual(("First.⟦1⟧", 1), output.Single());
            Assert.AreEqual(1, checks);
        }
        finally { release.TrySetResult(); }
        var answer = await pending;
        Assert.AreEqual(3, checks);
        Assert.AreEqual(("\nSecond.⟦2⟧", 2), output.Last());
        Assert.AreEqual(answer.DisplayText, string.Concat(output.Select(x => x.Text)));
        Assert.AreEqual("First.\nSecond.", answer.Text);
        Assert.AreEqual("knowledge-file", answer.Sources.Last().Kind);
    }

    [TestMethod]
    public async Task PrivateThinkingBeforeNumberedStepsIsNeverDisplayed()
    {
        var prefix = new[]
        {
            FakeClaudeGateway.Ev("""{"type":"message_start"}"""),
            FakeClaudeGateway.Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}"""),
            FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"private"}}"""),
            FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"hidden"}}"""),
            FakeClaudeGateway.Ev("""{"type":"content_block_stop","index":0}""")
        };
        var first = Block(2, "Open Agents.", 0).ToArray();
        // Claude can send the citation before its text.
        (first[1], first[2]) = (first[2], first[1]);
        var blocks = prefix.Concat(Block(1, "1. ")).Concat(first)
            .Concat(Block(3, "\n\n2. ")).Concat(Block(4, "Choose New agent.", 1));
        var sections = new List<string>();
        var reply = await Read(Stream(blocks), (s, _) => sections.Add(s));
        Assert.HasCount(2, sections);
        Assert.AreEqual("1. Open Agents.⟦1⟧\n\n2. Choose New agent.⟦2⟧", string.Concat(sections));
        Assert.AreEqual(string.Concat(sections), reply.DisplayText);
    }

    [TestMethod]
    public async Task ListFormattingAndFragmentsWaitForACitedSentenceAndChecksAreBounded()
    {
        var parts = Block(0, "1. ").Concat(Block(1, "Click Publish", 0)).Concat(Block(2, "."))
            .Concat(Block(3, "\n2. ")).Concat(Block(4, "Then read ", 0)).Concat(Block(5, "the manual.", 1))
            .Concat(Enumerable.Range(6, 14).SelectMany(i => Block(i, $"\n{i}. More details.", 1)));
        var sections = new List<string>();
        var checks = 0;
        var answer = await Read(Stream(parts), (s, _) => sections.Add(s), _ => { checks++; return Task.FromResult(true); });
        Assert.AreEqual("1. Click Publish⟦1⟧.", sections[0]);
        Assert.AreEqual("\n2. Then read ⟦1⟧the manual.⟦2⟧", sections[1]);
        Assert.HasCount(12, sections);
        Assert.AreEqual(13, checks);
        Assert.StartsWith(string.Concat(sections), answer.DisplayText);
        Assert.EndsWith("19. More details.⟦2⟧", answer.DisplayText);
    }

    [TestMethod]
    public async Task UncitedInvalidOrOutOfOrderBlocksCannotOpenTheStream()
    {
        foreach (var first in new[] {
            Block(0, "Uncited."), Block(0, "123."), Block(0, "Out of range.", 99), Block(0, "Mixed.", 0, -1),
            Block(0, "Typed ⟦1⟧.", 0), Block(3, "Missing earlier content.", 0),
            Block(0, "Never closed.", 0).SkipLast(1)
        })
        {
            var answer = await Read(Stream(first.Concat(Block(1, " Later.", 1))),
                (_, _) => Assert.Fail("Unsafe early release"));
            Assert.IsNotNull(answer);
        }
        var checks = 0;
        await Read(Stream(Block(0, "Buffered.", 0)), null, _ => Task.FromResult(++checks == 1));
        Assert.AreEqual(1, checks);
    }

    [TestMethod]
    public async Task AnUncitedGapStopsFurtherSectionsButPreservesTheFinalResponse()
    {
        var blocks = Block(0, "First.", 0).Concat(Block(1, " Important condition.")).Concat(Block(2, " Last.", 1));
        var sections = new List<string>();
        var reply = await Read(Stream(blocks), (s, _) => sections.Add(s));
        Assert.AreEqual("First.⟦1⟧", sections.Single());
        Assert.AreEqual("First.⟦1⟧ Important condition. Last.⟦2⟧", reply.DisplayText);
        Assert.HasCount(2, reply.Sources);
    }

    [TestMethod]
    public async Task TruncationToolsAndErrorsCannotCommitEarlierSections()
    {
        foreach (var end in new[] { "max_tokens", "tool_use", "error", "server_tool_use" })
        {
            var blocks = Block(0, "An authorized sentence.", 0);
            if (end == "error") blocks = blocks.Append(FakeClaudeGateway.Ev("""{"type":"error","error":{"type":"busy"}}"""));
            if (end.Contains("tool")) blocks = blocks.Append(new JsonObject { ["type"] = "content_block_start",
                ["index"] = 1, ["content_block"] = new JsonObject { ["type"] = end } });
            var sections = new List<string>();
            var reply = await Read(Stream(blocks, end == "max_tokens" ? end : "end_turn"), (s, _) => sections.Add(s));
            Assert.AreEqual("An authorized sentence.⟦1⟧", sections.Single());
            Assert.IsEmpty(reply.Sources);
            Assert.IsFalse(reply.Text.Contains("authorized sentence"));
        }
    }

    [TestMethod]
    public async Task CancellationDuringValidationPreventsSectionDelivery()
    {
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Read(Stream(Block(0, "Do not display.", 0)), (_, _) => Assert.Fail("Delivered after Stop"),
                _ => { stop.Cancel(); return Task.FromResult(true); }, stop.Token));
    }

    [TestMethod]
    public async Task WithdrawingEvenAnUncitedSourceStopsTheNextSectionAndFinalAnswer()
    {
        await using var db = new BlabboDbContext(new DbContextOptionsBuilder<BlabboDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var owner = new Account { OwnerUserId = "test" };
        var agent = new Agent { AccountId = owner.Id, Status = "Enabled", KnowledgeEverPublished = true,
            Origins = [new() { AccountId = owner.Id, Origin = "https://example.org" }] };
        var session = new VisitorSession { AccountId = owner.Id, AgentId = agent.Id,
            HostOrigin = agent.Origins.Single().Origin, ExpiresUtc = DateTime.UtcNow.AddHours(1) };
        var thread = new Conversation { AccountId = owner.Id, AgentId = agent.Id, VisitorSessionId = session.Id };
        var library = new KnowledgeLibrary { AccountId = owner.Id, KnowledgeBaseId = "base", State = "Ready" };
        for (int i = 0; i < 2; i++)
            library.Sources.Add(new() { AccountId = owner.Id, LibraryId = library.Id, DataSourceId = i.ToString(),
                LastSuccessfulSyncUtc = DateTime.UtcNow, VisitorEligible = true, ApprovalVersion = 1 });
        var grants = JsonSerializer.Serialize(library.Sources.Select(s => new KnowledgeSourceGrant(s.Id, 1, Guid.NewGuid(), null)));
        db.AddRange(owner, agent, session, library, new AgentKnowledgeLibrary { AccountId = owner.Id, AgentId = agent.Id,
            LibraryId = library.Id, VisitorSourceGrantsJson = grants });
        await db.SaveChangesAsync();
        var options = new KnowledgeOptions { PilotAccounts = [owner.Id], AwsAccountId = "123456789012",
            ServiceRoleArn = "arn:aws:iam::123456789012:role/service", RetrievalRoleArn = "arn:aws:iam::123456789012:role/read" };
        var retrieval = new KnowledgeRetrieval(db, options, null!, TimeProvider.System, new EphemeralDataProtectionProvider());
        var turn = new KnowledgeTurn(agent, "Help", session, thread);
        var reads = KnowledgeVisitorAccess.ReadSources(library, grants).Values.ToArray();
        Assert.HasCount(2, reads);
        var events = new List<string>();
        async IAsyncEnumerable<JsonObject> Withdraw()
        {
            foreach (var part in Block(0, "Allowed.", 0)) yield return part;
            Assert.HasCount(1, events);
            library.Sources.Last().VisitorEligible = false;
            await db.SaveChangesAsync();
            await foreach (var part in Stream(Block(1, " Withheld.", 0))) yield return part;
        }
        var result = await Read(Withdraw(), (text, _) => events.Add(text), ct => retrieval.IsCurrentAsync(turn, reads, ct));
        Assert.AreEqual("Allowed.⟦1⟧", events.Single());
        Assert.AreEqual(KnowledgeResponseService.Unavailable, result.Text);
        Assert.IsEmpty(result.Sources);
    }
}
