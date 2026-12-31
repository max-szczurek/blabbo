using System.Net.Http.Headers;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Blabbo.Tests.Unit;

public sealed partial class ManagementWriteTests
{
    [TestMethod]
    public async Task McpPublishesOnlyTheReviewedRevisionThroughTheOfficialClient()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BlabboDbContext>().UseSqlite(connection).Options;
        await using var db = new FixtureDb(options);
        await db.Database.EnsureCreatedAsync();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        var foreign = new Agent { Name = "outside", AccountId = b.Id };
        db.AddRange(a, b, foreign);
        var keys = new ManagementKeys(db, TimeProvider.System);
        var key = await keys.CreateAsync(a, "mcp", 7, default);
        await using var app = await StartAsync(options);
        using var http = app.GetTestClient();
        var endpoint = new Uri("https://localhost/mcp");
        async Task<int> Ping(string? origin = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (origin != null) req.Headers.Add("Origin", origin);
            req.Headers.Add("Accept", "application/json, text/event-stream");
            req.Content = new StringContent("""{"jsonrpc":"2.0","method":"ping","id":1}""", System.Text.Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(req);
            return (int)res.StatusCode;
        }
        Assert.AreEqual(401, await Ping());
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        Assert.AreEqual(403, await Ping("https://untrusted.example"));
        Assert.AreEqual(200, await Ping("https://blabbo.dev"));
        // Exercise the same protocol version and notification flow as the console.
        async Task<string> ConsolePost(string payload, int expected, bool initialize = false)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Add("Origin", "https://blabbo.dev");
            req.Headers.Add("Accept", "application/json, text/event-stream");
            if (!initialize) req.Headers.Add("MCP-Protocol-Version", "2025-11-25");
            req.Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            Assert.AreEqual(expected, (int)res.StatusCode, text);
            return text;
        }
        StringAssert.Contains(await ConsolePost("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"blabbo-console","version":"1.0"}}}""", 200, true), "2025-11-25");
        await ConsolePost("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""", 202);
        StringAssert.Contains(await ConsolePost("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_agents","arguments":{}}}""", 200), "structuredContent");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.IsTrue(tools.Count >= 50);
        Assert.IsFalse(tools.Any(t => t.JsonSchema.GetRawText().Contains("bearerToken")));
        Assert.IsTrue(tools.Single(t => t.Name == "list_agents").ProtocolTool.Annotations!.ReadOnlyHint);
        async Task<JsonElement> Call(string name, object input, int expected = 200)
        {
            var arguments = JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);
            var json = JsonSerializer.SerializeToElement(result.StructuredContent);
            Assert.AreEqual(expected, json.GetProperty("status").GetInt32(), json.GetRawText());
            Assert.AreEqual(expected >= 400, result.IsError == true);
            Assert.AreEqual(json.GetRawText(), result.Content.OfType<TextContentBlock>().Single().Text);
            return json;
        }
        await Call("get_agent", new { agentId = foreign.Id }, 404);
        await Call("list_agents", new { accountId = b.Id }, 400);
        await Call("create_connection", new { requestId = Guid.NewGuid(), body = new { bearerToken = "forbidden" } }, 400);
        await Call("list_libraries", new { }, 404);
        var original = new { requestId = Guid.NewGuid(), body = new { name = "Example", appearance = new { title = "First" } } };
        var created = await Call("create_agent", original, 201);
        var agentId = created.GetProperty("data").GetProperty("id").GetGuid();
        Assert.IsTrue((await Call("create_agent", original, 201)).GetProperty("replayed").GetBoolean());
        var list = (await Call("list_agents", new { size = 1 })).GetProperty("data");
        Assert.AreEqual(1, list.GetProperty("total").GetInt32());
        Assert.AreEqual(agentId, list.GetProperty("items")[0].GetProperty("id").GetGuid());
        var published = await Call("publish_agent", new { agentId, ifMatch = created.GetProperty("etag"), requestId = Guid.NewGuid() });
        var tag = published.GetProperty("etag");
        await Call("update_draft", new { agentId, ifMatch = tag, requestId = Guid.NewGuid(),
            body = new { limits = new { managedDailyMonitorOnly = true, warnAt = 70 } } }, 400);
        var policy = await Call("update_draft", new { agentId, ifMatch = tag, requestId = Guid.NewGuid(),
            body = new { limits = new { managedDailyMonitorOnly = true } } });
        var edit = await Call("update_draft", new { agentId, ifMatch = policy.GetProperty("etag"), requestId = Guid.NewGuid(),
            body = new { appearance = new { title = "Second" } } });
        var view = (await Call("get_agent", new { agentId })).GetProperty("data");
        Assert.IsTrue(view.GetProperty("draft").GetProperty("limits").GetProperty("managedDailyMonitorOnly").GetBoolean());
        Assert.IsFalse(view.GetProperty("published").GetProperty("limits").GetProperty("managedDailyMonitorOnly").GetBoolean());
        Assert.AreEqual("First", view.GetProperty("published").GetProperty("appearance").GetProperty("title").GetString());
        Assert.AreEqual("Second", view.GetProperty("draft").GetProperty("appearance").GetProperty("title").GetString());
        await Call("publish_agent", new { agentId, ifMatch = tag, requestId = Guid.NewGuid() }, 412);
        await Call("publish_agent", new { agentId, ifMatch = edit.GetProperty("etag"), requestId = Guid.NewGuid() });
        var final = await Call("get_agent", new { agentId });
        Assert.AreEqual("Second", final.GetProperty("data").GetProperty("published").GetProperty("appearance").GetProperty("title").GetString());
        await Call("delete_agent", new { agentId, ifMatch = final.GetProperty("etag"), requestId = Guid.NewGuid() }, 204);
        Assert.IsTrue(await keys.RevokeAsync(a, key.Id, default));
        Assert.AreEqual(401, await Ping());
    }
}
