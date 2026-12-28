using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Unit;

public sealed partial class ManagementWriteTests
{
    [TestMethod]
    public async Task KnowledgeRequiresExplicitCurrentPublishedSourceApproval()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BlabboDbContext>().UseSqlite(connection).Options;
        await using var db = new FixtureDb(options);
        await db.Database.EnsureCreatedAsync();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        var c = new Account { OwnerUserId = "c" };
        var root = new Agent { Name = "demo", AccountId = a.Id, Status = "Enabled" };
        db.AddRange(a, b, c, root);
        var keys = new ManagementKeys(db, TimeProvider.System);
        var key = await keys.CreateAsync(a, "writer", 7, default);
        var other = await keys.CreateAsync(b, "writer", 7, default);
        var nonPilot = await keys.CreateAsync(c, "writer", 7, default);
        await using var app = await StartAsync(options, a.Id, b.Id);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/api/v1/");
        var agent = $"agents/{root.Id}";
        var selection = agent + "/knowledge";
        string? tag = null;
        async Task<JsonElement> Call(string method, string path, int status, object? data = null,
            string? revision = null, string? credential = null, Guid? nonce = null)
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential ?? key.Secret);
            if (revision != null) req.Headers.Add("If-Match", revision);
            req.Headers.Add("Idempotency-Key", (nonce ?? Guid.NewGuid()).ToString());
            if (data != null) req.Content = data as HttpContent ?? JsonContent.Create(data);
            using var res = await client.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            Assert.AreEqual(status, (int)res.StatusCode, $"{method} {path} {text}");
            Assert.IsFalse(text.Contains("documents/") || text.Contains("provider-only") || text.Contains("grantId"));
            tag = res.Headers.ETag?.ToString();
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
        await Call("GET", "libraries", 404, credential: nonPilot.Secret);
        var nonce = Guid.NewGuid();
        var lib = await Call("POST", "libraries", 201, new { name = "test" }, nonce: nonce);
        var replay = await Call("POST", "libraries", 201, new { name = "test" }, nonce: nonce);
        var lid = lib.GetProperty("id").GetGuid();
        Assert.AreEqual(lid, replay.GetProperty("id").GetGuid());
        var path = $"libraries/{lid}";
        await Call("GET", path, 404, credential: other.Secret);
        await Call("GET", selection, 404, credential: other.Secret);
        await Call("GET", path, 200);
        var old = tag;
        await Call("PATCH", path, 202, new { name = "renamed" }, tag);
        await Call("DELETE", path, 412, revision: old);
        await Call("GET", path, 200);
        await Call("POST", path + "/sources", 422, new { kind = "text", title = "A", text = "test", permission = false }, tag);
        foreach (var title in new[] { "A", "B" })
        {
            await Call("GET", path, 200);
            await Call("POST", path + "/sources", 202, new { kind = "text", title, text = "Example documentation", permission = true }, tag);
        }
        foreach (var op in new[] { "sync", "progress", "progress" })
        {
            await Call("GET", path, 200);
            await Call("POST", path + "/" + op, 202, revision: tag);
        }
        var ready = await Call("GET", path, 200);
        Assert.AreEqual("Ready", ready.GetProperty("state").GetString());
        var approved = ready.GetProperty("sources")[0];
        var sourceId = approved.GetProperty("id").GetGuid();
        var version = approved.GetProperty("approvalVersion").GetInt32();
        object Body(int v) => new { libraries = new[] { lid }, required = true, visitorSources = new[] { new { sourceId, sourceVersion = v } } };
        await Call("GET", selection, 200);
        var before = tag;
        await Call("PUT", selection, 400, new { libraries = new[] { lid }, required = true }, before);
        await Call("PUT", selection, 422, Body(version - 1), before);
        await Call("PUT", selection, 422, new { libraries = new[] { Guid.NewGuid() }, required = false, visitorSources = Array.Empty<object>() }, before);
        await Call("PUT", selection, 200, Body(version), before);
        await Call("PUT", selection, 412, Body(version), before);
        var draft = await Call("GET", selection, 200);
        Assert.AreEqual(0, draft.GetProperty("published").GetProperty("visitorSources").GetArrayLength());
        Assert.AreEqual(1, draft.GetProperty("effective").GetProperty("visitorSources").GetArrayLength());
        await Call("POST", agent + "/publish", 200, revision: tag);
        var reads = await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default);
        Assert.AreEqual(sourceId, reads.Single().SourceId);
        // No visibility call. One approved document, one private, same library.
        var sibling = ready.GetProperty("sources")[1];
        var siblingId = sibling.GetProperty("id").GetGuid();
        var siblingVersion = sibling.GetProperty("approvalVersion").GetInt32();
        var savedVersion = draft.GetProperty("effective").GetProperty("visitorSources")[0].GetProperty("sourceVersion").GetInt32();
        var both = new { libraries = new[] { lid }, required = true, visitorSources = new[] {
            new { sourceId, sourceVersion = savedVersion }, new { sourceId = siblingId, sourceVersion = siblingVersion } } };
        var live = await Call("GET", selection, 200);
        JsonElement State(JsonElement snapshot, Guid id) => snapshot.GetProperty("sources").EnumerateArray()
            .Single(x => x.GetProperty("sourceId").GetGuid() == id).GetProperty("status");
        Assert.AreEqual("Live", State(live, sourceId).GetProperty("visitorAccess").GetString());
        Assert.AreEqual("Private", State(live, siblingId).GetProperty("draftApproval").GetString());
        Assert.AreEqual("Ready", State(live, siblingId).GetProperty("processing").GetString());
        var revision = tag;
        var change = new { sourceId = siblingId, sourceVersion = siblingVersion, approved = true };
        await Call("PATCH", selection, 404, change, revision, other.Secret);
        await Call("PATCH", selection, 404, change, revision, nonPilot.Secret);
        await Call("PATCH", selection, 428, change);
        await Call("PATCH", selection, 400, new { sourceId, sourceVersion = savedVersion }, revision);
        await Call("PATCH", selection, 422, change with { sourceVersion = siblingVersion + 1 }, revision);
        await Call("PATCH", selection, 422, change with { approved = false }, revision);
        var requestId = Guid.NewGuid();
        await Call("PATCH", selection, 200, change, revision, nonce: requestId);
        await Call("PATCH", selection, 200, change, revision, nonce: requestId);
        await Call("PATCH", selection, 409, change with { approved = false }, revision, nonce: requestId);
        await Call("PATCH", selection, 412, change, revision);
        var updated = await Call("GET", selection, 200);
        Assert.AreEqual("Approved", State(updated, siblingId).GetProperty("draftApproval").GetString());
        Assert.AreEqual("Off", State(updated, siblingId).GetProperty("visitorAccess").GetString());
        Assert.IsTrue(updated.GetProperty("effective").GetProperty("required").GetBoolean());
        Assert.AreEqual(2, updated.GetProperty("effective").GetProperty("visitorSources").GetArrayLength());

        using var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp
        }, http));
        async Task<JsonElement> Tool(string name, object input, int status = 200)
        {
            var args = JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = JsonSerializer.SerializeToElement((await mcp.CallToolAsync(name, args)).StructuredContent);
            Assert.AreEqual(status, result.GetProperty("status").GetInt32(), result.GetRawText());
            return result;
        }
        var read = await Tool("get_knowledge", new { agentId = root.Id });
        Assert.AreEqual(updated.GetRawText(), read.GetProperty("data").GetRawText());
        var remove = new { agentId = root.Id, ifMatch = read.GetProperty("etag"), requestId = Guid.NewGuid(),
            body = new { sourceId, sourceVersion = savedVersion, approved = false } };
        await Tool("set_source_approval", remove);
        await Tool("set_source_approval", remove with { requestId = Guid.NewGuid() }, 412);
        var pending = await Call("GET", selection, 200);
        Assert.IsTrue(State(pending, sourceId).GetProperty("pendingRemoval").GetBoolean());
        Assert.AreEqual("Live", State(pending, sourceId).GetProperty("visitorAccess").GetString());
        Assert.AreEqual("Approved", State(pending, siblingId).GetProperty("draftApproval").GetString());
        await Tool("set_source_approval", new { agentId = root.Id, ifMatch = tag, requestId = Guid.NewGuid(),
            body = new { sourceId, sourceVersion = savedVersion, approved = true } });
        Assert.AreEqual(reads.Single(), (await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default)).Single());
        await Call("GET", selection, 200);
        await Call("POST", agent + "/publish", 200, revision: tag);
        var published = await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default);
        Assert.AreEqual(2, published.Count);
        var renewed = published.Single(r => r.SourceId == sourceId);
        Assert.AreNotEqual(reads.Single().VisitorGrantId, renewed.VisitorGrantId);
        both.visitorSources[1] = new { sourceId = siblingId, sourceVersion = published.Single(r => r.SourceId == siblingId).SourceVersion!.Value };
        // A standalone append, edit and removal must not rotate unrelated published reads.
        async Task CheckReads(params KnowledgeRead[] expected)
        {
            var actual = await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default);
            Assert.IsTrue(actual.SetEquals(expected));
        }
        async Task ProcessSource(KnowledgeRead[] expected, params string[] steps)
        {
            foreach (var step in steps)
            {
                await Call("GET", path, 200);
                await Call("POST", path + "/" + step, 202, revision: tag);
                await CheckReads(expected);
            }
        }
        await Call("GET", path, 200);
        await Call("POST", path + "/sources", 202, new { kind = "text", title = "C", text = "Private", permission = true }, tag);
        await CheckReads(published.ToArray());
        await ProcessSource(published.ToArray(), "sync", "progress");
        await Call("GET", path, 200);
        await Call("PUT", path + "/sources/" + siblingId, 202,
            new { kind = "text", title = "B revised", text = "Private revision", permission = true }, tag);
        await CheckReads(renewed);
        await ProcessSource([renewed], "sync", "progress");
        Assert.AreEqual("Off", State(await Call("GET", selection, 200), siblingId).GetProperty("visitorAccess").GetString());
        var visibility = path + "/sources/" + siblingId + "/visibility";
        foreach (var visitorEligible in new[] { false, true })
        {
            await Call("GET", path, 200);
            await Call("PUT", visibility, 202, new { visitorEligible }, tag);
            Assert.AreEqual(renewed, (await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default)).Single());
        }
        await Call("GET", selection, 200);
        await Call("PUT", selection, 422, both, tag);
        Assert.AreEqual(0, (await KnowledgeVisitorAccess.CurrentReadsAsync(db, b.Id, root.Id, [lid], default)).Count);
        // Delete a currently published source, not just a private replacement.
        var revised = await Call("GET", path, 200);
        both.visitorSources[1] = new { sourceId = siblingId, sourceVersion = revised.GetProperty("sources")
            .EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == siblingId).GetProperty("approvalVersion").GetInt32() };
        await Call("GET", selection, 200);
        await Call("PUT", selection, 200, both, tag);
        await CheckReads(renewed);
        await Call("GET", selection, 200);
        await Call("POST", agent + "/publish", 200, revision: tag);
        Assert.AreEqual(2, (await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default)).Count);
        await Call("GET", path, 200);
        await Call("DELETE", path + "/sources/" + siblingId, 202, revision: tag);
        await CheckReads(renewed);
        await ProcessSource([renewed], "sync", "progress");
        var removing = await Call("GET", path, 200);
        Assert.AreEqual("Removing", removing.GetProperty("sources").EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == siblingId).GetProperty("processing").GetString());
        await ProcessSource([renewed], "progress", "progress");
        var remaining = await Call("GET", path, 200);
        Assert.AreEqual("Ready", remaining.GetProperty("state").GetString());
        Assert.IsFalse(remaining.GetProperty("sources").EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == siblingId));
        await Call("GET", path, 200);
        await Call("PUT", path + "/sources/" + sourceId, 202, new { kind = "text", title = "Changed", text = "Revised document", permission = true }, tag);
        Assert.AreEqual(0, (await KnowledgeVisitorAccess.CurrentReadsAsync(db, a.Id, root.Id, [lid], default)).Count);
        await Call("GET", selection, 200);
        await Call("PUT", selection, 422, Body(version), tag);
        await Call("GET", path, 200);
        using var file = new MultipartFormDataContent();
        file.Add(new StringContent("true"), "permission");
        file.Add(new StringContent("A test file."), "file", "readme.md");
        await Call("POST", path + "/sources", 202, file, tag);
        var final = (await Call("GET", path, 200)).GetProperty("sources");
        Assert.AreEqual(3, final.GetArrayLength());
        await Call("DELETE", path + "/sources/" + final[2].GetProperty("id").GetGuid(), 202, revision: tag);
        await Call("GET", path, 200);
        await Call("DELETE", path, 202, revision: tag);
        await Call("GET", path, 200);
        await Call("POST", path + "/progress", 202, revision: tag);
        await Call("GET", path, 404);
    }

    private sealed class DocumentStore : IKnowledgeDocumentStore
    {
        public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Provider : IKnowledgeProvider
    {
        public Task<string> CreateLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => Task.FromResult("provider-only");
        public Task<string?> FindLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => Task.FromResult<string?>(nullState ? null : "ACTIVE");
        private bool nullState;
        public Task<string> CreateSourceAsync(KnowledgeLibrary l, KnowledgeSource s, CancellationToken ct) => Task.FromResult("provider-only");
        private readonly Dictionary<Guid, string> removals = [];
        public Task<string> SourceStateAsync(KnowledgeLibrary l, KnowledgeSource s, CancellationToken ct)
        {
            if (!removals.TryGetValue(s.Id, out var state)) return Task.FromResult("AVAILABLE");
            removals[s.Id] = "ABSENT";
            return Task.FromResult(state);
        }
        public Task<string> StartAsync(KnowledgeLibrary l, KnowledgeSource s, CancellationToken ct) => Task.FromResult("provider-only");
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary l, KnowledgeSource s, CancellationToken ct) => Task.FromResult(new KnowledgeSync("COMPLETE", 1, 0));
        public Task DeleteAsync(string id, CancellationToken ct) { nullState = true; return Task.CompletedTask; }
        public Task DeleteSourceAsync(KnowledgeLibrary l, KnowledgeSource s, CancellationToken ct)
        {
            removals.Add(s.Id, "DELETING");
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary l, Guid a, Guid r, string query, CancellationToken ct, bool forVisitors = false) => throw new NotSupportedException();
    }
}
