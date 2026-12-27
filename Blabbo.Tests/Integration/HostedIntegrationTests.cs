using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Outbound;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

public partial class McpToolTests
{
    [TestMethod]
    public async Task HostedIntegrationUiProvisionsAKeyAndStreamsScopedReadOnlyTools()
    {
        HostMcp? mcp = null;
        await using var env = await Env.StartAsync(services =>
        {
            services.RemoveAll<IMcpGateway>();
            services.AddScoped<IMcpGateway>(sp => mcp ??= new HostMcp(sp.GetRequiredService<IOutboundHttpClientFactory>()));
        });
        using var scope = env.Factory.Services.CreateScope();
        var connections = scope.ServiceProvider.GetRequiredService<IConnectionService>();
        var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
        var saved = await connections.CreateAsync(env.AccountId, new ConnectionInput
        {
            Name = "Inventory MCP", BaseUrl = $"http://inventory.example.test:{env.McpPort}/mcp"
        });
        Assert.IsTrue(saved.Success, string.Join("; ", saved.Errors));
        var connection = saved.Connection!;

        const string createPath = "/HostedIntegrations/Edit";
        var form = await env.Owner.GetStringAsync(createPath);
        using var create = await WebHelpers.PostAsync(env.Owner, createPath, WebHelpers.Token(form), new()
        {
            ["Input.Name"] = "Integration QA", ["Input.AgentId"] = env.Agent.Id.ToString(),
            ["Input.HistoryMode"] = "Host", ["Input.ConnectionId"] = connection.Id.ToString(),
            ["Input.CredentialMode"] = "PerTurn", ["Input.WorkspaceArgument"] = "organization",
            ["Input.AllowedTools"] = "get_stock\ndelete_part", ["Input.Enabled"] = "true"
        });
        Assert.AreEqual(HttpStatusCode.Redirect, create.StatusCode);
        var editPath = create.Headers.Location!.OriginalString;
        var integrationId = Guid.Parse(editPath.Split('/').Last());
        var edit = await env.Owner.GetStringAsync(editPath);
        StringAssert.Contains(edit, "Integration QA");
        using var createKey = await WebHelpers.PostAsync(env.Owner, editPath + "?handler=CreateKey",
            WebHelpers.Token(edit), new() { ["KeyName"] = "Staging backend" });
        Assert.AreEqual(HttpStatusCode.OK, createKey.StatusCode);
        var disclosure = await createKey.Content.ReadAsStringAsync();
        var key = Regex.Match(disclosure, @"ad_host_[a-f0-9]{32}\.[A-F0-9]{64}").Value;
        Assert.IsFalse(string.IsNullOrEmpty(key));
        Assert.IsTrue(createKey.Headers.CacheControl!.NoStore);
        Assert.IsFalse((await env.Owner.GetStringAsync(editPath)).Contains(key, StringComparison.Ordinal));

        var otherEmail = TestDb.NewTestEmail();
        var otherSecret = WebHelpers.NewSecret();
        try
        {
            await using var otherAccount = WebHelpers.Factory(otherSecret, otherEmail);
            using var other = otherAccount.NewClient();
            await WebHelpers.LoginAsync(other, otherEmail, otherSecret);
            Assert.AreEqual(HttpStatusCode.NotFound, (await other.GetAsync(editPath)).StatusCode);
        }
        finally { await TestDb.DeleteUserAsync(otherEmail); }

        var user = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        using var host = ScopedHost(env, key, user, workspace);
        var root = IntegrationPath(integrationId);
        using var noDelegate = await host.PostAsJsonAsync(root + "/turns",
            new { messages = new[] { new { role = "user", text = "Find stock." } } });
        Assert.AreEqual(HttpStatusCode.BadRequest, noDelegate.StatusCode);
        host.DefaultRequestHeaders.Add("X-Blabbo-Mcp-Token", "synthetic-per-turn-inventory-token");
        using var wrongIntegration = await host.PostAsJsonAsync(IntegrationPath(Guid.NewGuid()) + "/turns",
            new { messages = new[] { new { role = "user", text = "Find stock." } } });
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongIntegration.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await host.GetAsync(root + "/conversations")).StatusCode);

        env.Claude.Script = CallThenAnswer("hosted__get_stock", """{"sku":"QA","organization":"override-attempt"}""");
        using var turn = await host.PostAsJsonAsync(root + "/turns",
            new { includeUsage = true, messages = new[] { new { role = "user", text = "Find stock." } } });
        Assert.AreEqual(HttpStatusCode.OK, turn.StatusCode);
        var stream = await turn.Content.ReadAsStringAsync();
        StringAssert.Contains(stream, "\"type\":\"done\"");
        Assert.AreEqual(2, stream.Split("\"type\":\"usage\"").Length - 1);
        StringAssert.Contains(stream, "\"round\":2");
        Assert.AreEqual(workspace.ToString(), mcp!.LastArguments!["organization"]!.GetValue<string>());
        var tool = env.Claude.Requests.First().Tools!.Single();
        Assert.AreEqual("hosted__get_stock", tool["name"]!.GetValue<string>());
        Assert.IsNull(tool["input_schema"]!["properties"]!["organization"]);
        Assert.IsFalse(await db.VisitorSessions.AnyAsync(row => row.AgentId == env.Agent.Id));
        Assert.IsFalse(await db.Conversations.AnyAsync(row => row.AgentId == env.Agent.Id));
        Assert.IsFalse(await db.ToolExecutions.AnyAsync(row => row.AgentId == env.Agent.Id));

        using var prior = env.Factory.NewClient();
        prior.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        prior.DefaultRequestHeaders.Add("X-AgentDock-User", user.ToString());
        prior.DefaultRequestHeaders.Add("X-AgentDock-Workspace", workspace.ToString());
        Assert.AreEqual(HttpStatusCode.OK, (await prior.GetAsync(root + "/attachment-policy")).StatusCode);
        prior.DefaultRequestHeaders.Add("X-Blabbo-User", Guid.NewGuid().ToString());
        Assert.AreEqual(HttpStatusCode.BadRequest, (await prior.GetAsync(root + "/attachment-policy")).StatusCode);

        var issued = await db.HostedIntegrationKeys.AsNoTracking().SingleAsync(row => row.IntegrationId == integrationId);
        Assert.AreEqual(32, issued.KeyHash.Length);
        var integrations = scope.ServiceProvider.GetRequiredService<HostedIntegrationService>();
        var writable = await integrations.SaveAsync(env.AccountId, integrationId, new HostedIntegrationInput
        {
            Name = "Integration QA", ConnectionId = connection.Id, CredentialMode = "PerTurn",
            WorkspaceArgument = "organization", AllowedTools = "get_stock\nwrite:delete_part", Enabled = true, PageContextEnabled = true
        }, CancellationToken.None);
        Assert.IsNotNull(writable.Integration);
        var pageRead = new
        {
            messages = new[] { new { role = "user", text = "What stock is available here?" } },
            pageContext = new { version = 1, page = new { id = "stock", title = "Stock" }, data = new { location = "QA Back Room" } }
        };
        env.Claude.Script = CallThenAnswer("hosted__delete_part", """{"sku":"QA"}""");
        var before = env.Claude.Requests.Count;
        using var contextual = await host.PostAsJsonAsync(root + "/turns", pageRead);
        StringAssert.Contains(await contextual.Content.ReadAsStringAsync(), """ "type":"done" """.Trim());
        var contextualRequest = env.Claude.Requests[before];
        Assert.AreEqual("hosted__get_stock", contextualRequest.Tools!.Single()["name"]!.GetValue<string>());
        StringAssert.Contains(contextualRequest.Messages.Last()["content"]![0]!["text"]!.GetValue<string>(), "QA Back Room");
        Assert.AreEqual("get_stock", mcp.LastToolName);

        using var limited = await host.PostAsJsonAsync(root + "/turns", new
        {
            messages = pageRead.messages, allowedMcpTools = new[] { "get_stock", "get_receipt" }
        });
        StringAssert.Contains(await limited.Content.ReadAsStringAsync(), "\"type\":\"done\"");
        Assert.AreEqual("hosted__get_stock", env.Claude.Requests[^2].Tools!.Single()["name"]!.GetValue<string>());
        StringAssert.Contains(env.Claude.Requests[^1].Messages.Last().ToJsonString(), "Tool unavailable.");
        Assert.AreEqual("get_stock", mcp.LastToolName);

        using var invalid = await host.PostAsJsonAsync(root + "/turns", new
        {
            messages = pageRead.messages, allowedMcpTools = new[] { "" }
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);

        var fileId = Guid.NewGuid();
        var limits = new AgentLimits { Attachments = new AttachmentPolicy { Enabled = true } };
        await db.Agents.Where(agent => agent.Id == env.Agent.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(agent => agent.LimitsJson, limits.ToJson()));
        MultipartFormDataContent StockSheet(string kind)
        {
            var multipart = new MultipartFormDataContent();
            multipart.Add(JsonContent.Create(new
            {
                turn = new { pageRead.messages, pageRead.pageContext, allowedMcpTools = Array.Empty<string>() },
                policy = new { allowedTypes = new[] { kind } }
            }), "request");
            multipart.Add(new StringContent("Part,Quantity\r\nFixture,60", System.Text.Encoding.UTF8, "text/csv"),
                fileId.ToString("D"), "counts.csv");
            return multipart;
        }

        using var blockedFile = StockSheet("pdf");
        using var blockedTurn = await host.PostAsync(root + "/attachment-turns", blockedFile);
        Assert.AreEqual(HttpStatusCode.BadRequest, blockedTurn.StatusCode);

        using var stockSheet = StockSheet("csv");
        before = env.Claude.Requests.Count;
        using var fileTurn = await host.PostAsync(root + "/attachment-turns", stockSheet);
        Assert.AreEqual(HttpStatusCode.OK, fileTurn.StatusCode, await fileTurn.Content.ReadAsStringAsync());
        StringAssert.Contains(await fileTurn.Content.ReadAsStringAsync(), """ "type":"done" """.Trim());
        var fileRequest = env.Claude.Requests[before];
        Assert.AreEqual(AttachmentContext.ToolName, fileRequest.Tools!.Single()["name"]!.GetValue<string>());
        StringAssert.Contains(fileRequest.Messages.Last().ToJsonString(), "counts.csv");
        Assert.AreEqual("get_stock", mcp.LastToolName);

        env.Claude.Script = CallThenAnswer("hosted__delete_part", """{"sku":"QA","organization":"override-attempt"}""");
        using var write = await host.PostAsJsonAsync(root + "/turns",
            new { messages = new[] { new { role = "user", text = "Delete part QA." } } });
        StringAssert.Contains(await write.Content.ReadAsStringAsync(), """ "type":"done" """.Trim());
        Assert.AreEqual("delete_part", mcp.LastToolName);
        Assert.AreEqual(workspace.ToString(), mcp.LastArguments!["organization"]!.GetValue<string>());

        var replacement = await integrations.CreateKeyAsync(env.AccountId, integrationId, "Replacement", CancellationToken.None);
        Assert.IsNotNull(await integrations.AuthenticateAsync(integrationId, key, CancellationToken.None));
        Assert.IsNotNull(await integrations.AuthenticateAsync(integrationId, replacement!, CancellationToken.None));
        using var revoked = await WebHelpers.PostAsync(env.Owner, $"{editPath}?handler=RevokeKey&keyId={issued.Id:D}",
            WebHelpers.Token(await env.Owner.GetStringAsync(editPath)));
        Assert.AreEqual(HttpStatusCode.Redirect, revoked.StatusCode);
        using var rejected = await host.PostAsJsonAsync(root + "/turns",
            new { messages = new[] { new { role = "user", text = "Find stock." } } });
        Assert.AreEqual(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.IsNotNull(await integrations.AuthenticateAsync(integrationId, replacement!, CancellationToken.None));
    }

    [TestMethod]
    public async Task ManagedHostedHistoryIsIsolatedByIntegrationUserAndWorkspace()
    {
        await using var env = await Env.StartAsync();
        using var scope = env.Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<HostedIntegrationService>();

        async Task<(string Root, string Key)> Create(string name)
        {
            var result = await service.SaveAsync(env.AccountId, null,
                new HostedIntegrationInput { Name = name, AgentId = env.Agent.Id, HistoryMode = HostedIntegration.ManagedHistory, PageContextEnabled = true },
                CancellationToken.None);
            Assert.IsNotNull(result.Integration);
            var id = result.Integration!.Id;
            return (IntegrationPath(id), (await service.CreateKeyAsync(env.AccountId, id, "Host", CancellationToken.None))!);
        }

        var first = await Create("First host");
        var second = await Create("Second host");
        var user = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        env.Claude.Script = (_, _) => FakeClaudeGateway.Text("hello from Blabbo");
        using var host = ScopedHost(env, first.Key, user, workspace);
        using var created = await host.PostAsync(first.Root + "/conversations", null);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var thread = (await created.Content.ReadFromJsonAsync<ConversationView>())!.Id;
        var path = first.Root + $"/conversations/{thread:D}";
        using var completed = await host.PostAsJsonAsync(path + "/turns", new
        {
            text = "Hi.",
            allowedMcpTools = Array.Empty<string>(),
            pageContext = new { version = 1, page = new { id = "stock", title = "Stock" }, data = new { example = "Transient snapshot" } }
        });
        Assert.AreEqual("text/event-stream", completed.Content.Headers.ContentType?.MediaType);
        StringAssert.Contains(await completed.Content.ReadAsStringAsync(), "\"type\":\"done\"");
        var history = await host.GetStringAsync(path);
        StringAssert.Contains(history, "hello from Blabbo");
        Assert.IsFalse(history.Contains("Transient snapshot", StringComparison.Ordinal));
        StringAssert.Contains(env.Claude.Requests.Single().Messages.Last()["content"]![0]!["text"]!.GetValue<string>(),
            "Transient snapshot");
        Assert.HasCount(1, (await host.GetFromJsonAsync<ConversationView[]>(first.Root + "/conversations"))!);
        Assert.AreEqual(HttpStatusCode.NotFound, (await host.PostAsJsonAsync(first.Root + "/turns",
            new { messages = new[] { new { role = "user", text = "Wrong mode." } } })).StatusCode);

        using var otherUser = ScopedHost(env, first.Key, Guid.NewGuid(), workspace);
        using var otherWorkspace = ScopedHost(env, first.Key, user, Guid.NewGuid());
        using var otherIntegration = ScopedHost(env, second.Key, user, workspace);
        Assert.AreEqual(HttpStatusCode.NotFound, (await otherUser.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await otherWorkspace.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await otherIntegration.GetAsync(second.Root + $"/conversations/{thread:D}")).StatusCode);
        Assert.HasCount(0, (await otherIntegration.GetFromJsonAsync<ConversationView[]>(second.Root + "/conversations"))!);
        Assert.HasCount(0, env.Claude.Requests.Single().Tools ?? []);
    }

    private static string IntegrationPath(Guid id) => $"/api/hosted-integrations/v1/{id:D}";

    private static HttpClient ScopedHost(Env env, string key, Guid user, Guid workspace)
    {
        var client = env.Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        client.DefaultRequestHeaders.Add("X-Blabbo-User", user.ToString());
        client.DefaultRequestHeaders.Add("X-Blabbo-Workspace", workspace.ToString());
        return client;
    }
}
