using System.Net;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Pages.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

public sealed partial class KnowledgePreviewTests
{
    private static async Task VerifySuiteAsync(AccountHarness a, AppFactory factory, HttpClient ownerA,
        HttpClient ownerB, string csrf, Agent agentA, KnowledgeLibrary next, RegressionCase test,
        FakeClaudeGateway claude, MetricSink metrics)
    {
        var cases = $"/Agents/Tests/{agentA.Id}";
        var savedUrl = $"{cases}?testId={test.Id}";
        // Exercise the same SQL queue as the hosted worker with deterministic dispatch.
        async Task<bool> Dispatch()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SuiteQueue>().ProcessAsync(default);
        }
        async Task<string> ReviewSuite(bool all)
        {
            using var response = await WebHelpers.PostAsync(ownerA, cases + "?handler=Review", csrf,
                new() { ["selection"] = all ? "all" : "selected", ["selected"] = test.Id.ToString() });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
        async Task Start(string token)
        {
            using var response = await WebHelpers.PostAsync(ownerA, cases + "?handler=Start", csrf, new() { ["ticket"] = token });
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        }
        var jobs = a.Db.SuiteRuns.AsNoTracking().Where(j => j.AgentId == agentA.Id);
        var selectedSuite = await ReviewSuite(false);
        StringAssert.Contains(selectedSuite, "2 turns");
        StringAssert.Contains(selectedSuite, "Knowledge retrieval");
        StringAssert.Contains(selectedSuite, "Historical benchmark");
        var ticket = WebHelpers.FieldValue(selectedSuite, "ticket");
        Assert.IsFalse(await jobs.AnyAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync(cases)).StatusCode);
        var sibling = new Agent { Name = "No suite access", AccountId = a.AccountId };
        a.Db.Agents.Add(sibling);
        await a.Db.SaveChangesAsync();
        var other = $"/Agents/Tests/{sibling.Id}";
        using var mismatch = await WebHelpers.PostAsync(ownerA, other + "?handler=Start", csrf, new() { ["ticket"] = ticket });
        Assert.AreEqual(HttpStatusCode.Redirect, mismatch.StatusCode);
        Assert.IsFalse(await a.Db.SuiteRuns.AnyAsync(x => x.AgentId == sibling.Id));
        Assert.IsFalse((await ownerA.GetStringAsync(other)).Contains("Run selected"));
        await Start(ticket);
        await Start(ticket);
        var queued = await jobs.SingleAsync();
        using var foreignStop = await WebHelpers.PostAsync(ownerA, other + "?handler=Cancel", csrf,
            new() { ["runId"] = queued.Id.ToString() });
        Assert.IsTrue((await jobs.SingleAsync()).Active);
        using var cancelled = await WebHelpers.PostAsync(ownerA, cases + "?handler=Cancel", csrf,
            new() { ["runId"] = queued.Id.ToString() });
        await Start(ticket);
        Assert.AreEqual("Cancelled", (await jobs.SingleAsync()).State);
        await Start(WebHelpers.FieldValue(await ReviewSuite(false), "ticket"));
        await jobs.Where(j => j.Active).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, "Running")
            .SetProperty(j => j.UpdatedUtc, DateTime.UtcNow.AddMinutes(-10)));
        Assert.IsFalse(await Dispatch());
        Assert.IsTrue(await jobs.AnyAsync(j => j.State == "Interrupted" && j.ProtectedClient == null));

        await using var suiteScope = factory.Services.CreateAsyncScope();
        var codec = suiteScope.ServiceProvider.GetRequiredService<SavedReplay>();
        var original = codec.Read<ReplayDefinition>(test, test.ProtectedDefinition)!;
        var firstStep = original.Steps.First();
        foreach (var check in new[] { "Passed", "Review", "Failed" })
        {
            var extra = new RegressionCase { AccountId = a.AccountId, AgentId = agentA.Id };
            var baseline = check == "Review" ? new ReplayMetrics("grounded", 1, 0, null, 1, 1, "") : null;
            extra.ProtectedDefinition = codec.Protect(extra, original with { Name = check,
                Steps = [firstStep with { Baseline = baseline }], Phrase = check == "Failed" ? "never-appears" : null });
            a.Db.RegressionCases.Add(extra);
        }
        await a.Db.SaveChangesAsync();
        var draftId = await a.Db.Agents.Where(x => x.DraftOfId == agentA.Id && x.DeletedUtc == null).Select(x => x.Id).SingleAsync();
        Task<int> Charges() => a.Db.UsageDailies.Where(x => x.AgentId == draftId).SumAsync(x => x.Turns);
        var charges = await Charges();
        var calls = claude.Requests.Count;
        var measured = metrics.Rows.Count;
        var all = await ReviewSuite(true);
        StringAssert.Contains(all, "5 turns");
        await Start(WebHelpers.FieldValue(all, "ticket"));
        Assert.AreEqual(calls, claude.Requests.Count);
        Assert.IsTrue(await Dispatch());
        var completed = await jobs.SingleAsync(j => j.State == "Completed");
        var results = System.Text.Json.JsonSerializer.Deserialize<SuiteItem[]>(completed.Progress)!;
        foreach (var status in new[] { "Passed", "Review", "Failed" })
            Assert.IsTrue(results.Any(i => i.Status == status), completed.Progress);
        Assert.AreEqual(charges + 5, await Charges());
        Assert.AreEqual(5, metrics.Rows.Skip(measured).Count(m => m.Traffic == "regression" && m.Accepted == 1));
        Assert.IsTrue(claude.Requests.Skip(calls).All(q => q.Tools == null));
        StringAssert.Contains(await ownerA.GetStringAsync(cases), "4/4 complete");
        Assert.AreEqual(4, await a.Db.RegressionCases.CountAsync(t => t.AgentId == agentA.Id && t.ProtectedEvidence != null));
        StringAssert.Contains(await ownerA.GetStringAsync($"/Agents/Edit/{agentA.Id}"), "Latest private suite");
        await a.Db.UsageDailies.Where(x => x.AgentId == draftId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Turns, 999999));
        StringAssert.Contains(await ReviewSuite(true), "exceed the available budget");
        await a.Db.UsageDailies.Where(x => x.AgentId == draftId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Turns, charges + 5));
        // Freeze the provider after a billable attempt. A second worker must not
        // take the lease, and cancellation or a new draft must stop turn two.
        foreach (var cancel in new[] { true, false })
        {
            var beforeAttempt = await Charges();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var script = claude.Script;
            async IAsyncEnumerable<JsonObject> Hold(ClaudeRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                await foreach (var chunk in script(request, ct)) yield return chunk;
            }
            claude.Script = Hold;
            await Start(WebHelpers.FieldValue(await ReviewSuite(false), "ticket"));
            var running = Dispatch();
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                var current = await jobs.SingleAsync(j => j.Active);
                StringAssert.Contains(await ownerA.GetStringAsync(cases), "1/2 turns started");
                Assert.IsFalse(await Dispatch());
                if (cancel)
                {
                    using var stop = await WebHelpers.PostAsync(ownerA, cases + "?handler=Cancel", csrf,
                        new() { ["runId"] = current.Id.ToString() });
                    Assert.AreEqual(HttpStatusCode.Redirect, stop.StatusCode);
                }
                else
                    await a.Db.Agents.Where(x => x.Id == draftId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Updated draft"));
            }
            finally
            {
                release.TrySetResult();
                claude.Script = script;
                await running;
            }
            Assert.AreEqual(beforeAttempt + 1, await Charges());
            Assert.AreEqual(cancel ? "Cancelled" : "Stale", (await jobs.OrderByDescending(x => x.CreatedUtc).FirstAsync()).State);
        }
        var beforeStale = await Charges();
        var staleTicket = WebHelpers.FieldValue(await ReviewSuite(false), "ticket");
        await Start(staleTicket);
        await a.Db.KnowledgeLibraries.Where(x => x.Id == next.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SourceSetVersion, x => x.SourceSetVersion + 1));
        Assert.IsTrue(await Dispatch());
        Assert.AreEqual(2, await jobs.CountAsync(j => j.State == "Stale"));
        Assert.AreEqual(beforeStale, await Charges());
        var stalePage = await ownerA.GetStringAsync(savedUrl);
        StringAssert.Contains(stalePage, "Stale");
        StringAssert.Contains(stalePage, "Answer hidden");
    }
}
