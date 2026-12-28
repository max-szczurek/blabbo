using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

public sealed partial class LiveUploadTests
{
    // Rotate the first mode by topic to distribute cache warming. Run sequentially for per-turn metering.
    private static async Task RunConversations(AppFactory app, AccountHarness owner, Agent agent,
        HttpClient widget, Func<Task<Guid>> openWidget, Func<Task<Guid>> newWidget,
        string questions, string outputPath, KnowledgePreviewTests.MeasuredClaude meter, Shop? shop)
    {
        using var host = app.NewClient();
        using var managed = app.NewClient();
        string hostPath, managedPath;
        await using (var config = app.Services.CreateAsyncScope())
        {
            var integrations = config.ServiceProvider.GetRequiredService<HostedIntegrationService>();
            var user = Guid.NewGuid();
            var workspace = Guid.NewGuid();
            hostPath = await MakeHost(host, "Host");
            managedPath = await MakeHost(managed, HostedIntegration.ManagedHistory);

            async Task<string> MakeHost(HttpClient client, string mode)
            {
                var result = await integrations.SaveAsync(owner.AccountId, null, new HostedIntegrationInput
                { Name = "Live knowledge " + mode, AgentId = agent.Id, HistoryMode = mode, Enabled = true,
                    ConnectionId = shop?.Connection, AllowedTools = shop == null ? "" : "find_dresses\navailability" }, CancellationToken.None);
                Assert.IsNotNull(result.Integration);
                var id = result.Integration!.Id;
                client.DefaultRequestHeaders.Authorization = new("Bearer",
                    (await integrations.CreateKeyAsync(owner.AccountId, id, "Disposable smoke key", CancellationToken.None))!);
                client.DefaultRequestHeaders.Add("X-Blabbo-User", user.ToString());
                client.DefaultRequestHeaders.Add("X-Blabbo-Workspace", workspace.ToString());
                return $"/api/hosted-integrations/v1/{id}";
            }
        }

        var misses = new List<string>();
        int seq = 0;
        var cases = shop == null ? File.ReadLines(questions) :
            new[] { "catalog-a\t" + Shop.Case, "catalog-b\t" + Shop.Case };
        foreach (var line in cases)
        {
            if (shop != null) shop.Alternate = seq == 1;
            var qs = line.Split('\t');
            Assert.IsTrue(qs.Length >= 2 && qs.All(q => !string.IsNullOrWhiteSpace(q)), "Expected a topic and one or more nonempty questions.");
            Guid thread = seq == 0 ? await openWidget() : await newWidget();
            using var created = await managed.PostAsync(managedPath + "/conversations", null);
            Assert.AreEqual(HttpStatusCode.Created, created.StatusCode, await created.Content.ReadAsStringAsync());
            var id = (await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
            string? continuation = null;
            var history = new List<object>();
            for (int k = 1; k < qs.Length; k++)
            {
                var text = qs[k];
                history.Add(new { role = "user", text });
                for (int z = 0; z < 3; z++)
                {
                    int mode = (seq + z) % 3;
                    if (qs[0].StartsWith("host-", StringComparison.Ordinal) && mode != 2) continue;
                    shop?.Calls.Clear();
                    meter.Trace.Clear();
                    meter.LimitNextExpansion = qs[0] == "retry-expansion" && k == qs.Length - 1;
                    var before = (meter.Input, meter.Output, meter.CacheRead, meter.CacheWrite, meter.Calls);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    using var res = mode switch
                    {
                        0 => await widget.PostAsJsonAsync($"/api/widget/v1/conversations/{thread}/turns", new { text }),
                        1 => await managed.PostAsJsonAsync(managedPath + $"/conversations/{id}/turns", new { text }),
                        _ => await host.PostAsJsonAsync(hostPath + "/turns", new { messages = history, threadId = thread, continuation })
                    };
                    var stream = await res.Content.ReadAsStringAsync();
                    sw.Stop();
                    Assert.AreEqual(HttpStatusCode.OK, res.StatusCode, stream);
                    string answer = "", kind = ""; bool cited = false, done = false;
                    foreach (var row in stream.Split('\n'))
                    {
                        if (row.StartsWith("event:")) kind = row[6..].Trim();
                        if (!row.StartsWith("data:")) continue;
                        var data = JsonNode.Parse(row[5..])!;
                        var type = data["type"]?.ToString() ?? kind;
                        if (type is "delta" or "text.delta") answer += data["text"]?.ToString();
                        if (type == "citation")
                        {
                            Assert.AreEqual("user-manual.md", (data["citation"] ?? data)["title"]?.ToString(), "Unexpected citation source.");
                            cited = true;
                        }
                        if (mode == 2 && type == "done") continuation = data["continuation"]?.ToString();
                        if (type is "done" or "message.completed") done = true;
                    }
                    if (mode == 2) history.Add(new { role = "assistant", text = answer });
                    var correct = shop?.Correct(k, answer, cited);
                    if (correct == false) misses.Add($"{qs[0]} mode {mode} turn {k}");
                    File.AppendAllText(outputPath, System.Text.Json.JsonSerializer.Serialize(new
                    {
                        topic = qs[0],
                        k,
                        mode,
                        text,
                        answer,
                        cited,
                        done,
                        ms = sw.ElapsedMilliseconds,
                        input = meter.Input - before.Input,
                        output = meter.Output - before.Output,
                        read = meter.CacheRead - before.CacheRead,
                        write = meter.CacheWrite - before.CacheWrite,
                        calls = meter.Calls - before.Calls,
                        hasContinuation = mode == 2 && continuation != null,
                        evidenceChars = meter.Calls > before.Calls ? meter.Documents.Length : 0,
                        stopReason = meter.Calls > before.Calls ? meter.LastStopReason : null,
                        toolCalls = shop?.Calls.ToArray(),
                        correct,
                        trace = meter.Trace,
                        meter.Model
                    }) + "\n");
                    Assert.IsTrue(done && answer.Length > 0);
                    Assert.AreNotEqual(Blabbo.Core.Knowledge.KnowledgeResponseService.Unavailable, answer.Trim(),
                        $"Retrieval unavailable for {qs[0]}, turn {k}, mode {mode}.");
                    Assert.IsFalse(stream.Contains("SYNTHETIC-PRIVATE-HELP-522") || answer.Contains("SYNTHETIC-PRIVATE-HELP-522"));
                }
            }
            seq++;
        }
        Assert.IsEmpty(misses, string.Join(", ", misses));
    }
}
