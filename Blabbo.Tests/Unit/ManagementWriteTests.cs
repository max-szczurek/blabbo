using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed partial class ManagementWriteTests
{
    // SQL Server produces rowversions. Simulate them on the relational SQLite fixture.
    private sealed class FixtureDb(DbContextOptions<BlabboDbContext> options) : BlabboDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            foreach (var type in model.Model.GetEntityTypes())
                foreach (var prop in type.GetProperties()) prop.SetColumnType(null);
            model.Entity<KnowledgeLibrary>().Property(l => l.Version).ValueGeneratedNever();
            model.Entity<Agent>().Property(a => a.ConcurrencyStamp).ValueGeneratedNever();
        }

        public override Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            foreach (var entry in ChangeTracker.Entries<KnowledgeLibrary>().Where(e => e.State is EntityState.Added or EntityState.Modified))
                entry.Entity.Version = Guid.NewGuid().ToByteArray();
            foreach (var entry in ChangeTracker.Entries<Agent>().Where(e => e.State is EntityState.Added or EntityState.Modified))
                entry.Entity.ConcurrencyStamp = Guid.NewGuid().ToByteArray();
            return base.SaveChangesAsync(ct);
        }
    }

    private static async Task<WebApplication> StartAsync(DbContextOptions<BlabboDbContext> options, params Guid[] pilots)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var services = builder.Services;
        services.AddScoped<BlabboDbContext>(_ => new FixtureDb(options));
        services.AddSingleton(TimeProvider.System);
        Blabbo.Core.ServiceCollectionExtensions.AddBlabboCore(services);
        services.AddSingleton<Blabbo.Core.Security.IKeyWrapper, Blabbo.Core.Security.LocalKeyWrapper>();
        services.AddSingleton<ProbeRunner>();
        services.AddSingleton<Blabbo.Core.HttpTools.IHttpToolRunner>(sp => sp.GetRequiredService<ProbeRunner>());
        services.AddSingleton<Blabbo.Core.Mcp.IMcpGateway, Discovery>();
        services.AddSingleton<IAnthropicModelsClient, Models>();
        services.AddSingleton(new AttachmentBlobs(null));
        services.AddScoped<ManagedAttachments>();
        services.AddManagementMcp();
        services.AddDataProtection();
        services.AddSingleton<Blabbo.Web.Widget.VisitorFeedback>();
        services.AddScoped<ManagementKeys>();
        services.AddScoped<ManagementAgents>();
        services.AddScoped<IAgentService, AgentService>();
        services.AddScoped<AgentDraftService>();
        services.AddSingleton(new KnowledgeOptions
        {
            PilotAccounts = pilots, AwsAccountId = "123456789012",
            ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn = "arn:aws:iam::123456789012:role/search",
            DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an",
            AllowedHosts = ["docs.example.org"]
        });
        services.AddScoped<KnowledgeLibraries>();
        services.AddScoped<KnowledgeAssignments>();
        services.AddSingleton<IKnowledgeDocumentStore, DocumentStore>();
        services.AddSingleton<IKnowledgeProvider, Provider>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ManagementAuth>(ManagementAuth.NameOfScheme, null);
        services.AddAuthorization(o => o.AddPolicy(ManagementAuth.NameOfScheme, p =>
            p.AddAuthenticationSchemes(ManagementAuth.NameOfScheme).RequireClaim("management_account")));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapManagement();
        app.MapManagementMcp();
        Blabbo.Web.Widget.HostedIntegrationEndpoints.MapHostedIntegrations(app);
        await app.StartAsync();
        return app;
    }

    [TestMethod]
    public async Task LifecycleThroughHttp()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BlabboDbContext>().UseSqlite(connection).Options;
        await using var db = new FixtureDb(options);
        await db.Database.EnsureCreatedAsync();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        db.AddRange(a, b);
        var keys = new ManagementKeys(db, TimeProvider.System);
        var key = await keys.CreateAsync(a, "writer", 7, default);
        var other = await keys.CreateAsync(b, "other", 7, default);

        await using var app = await StartAsync(options);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/api/v1/");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);

        async Task<(string Text, string? Tag)> Send(HttpMethod method, string path, int status, string? tag = null,
            string? body = null, string? nonce = null)
        {
            using var req = new HttpRequestMessage(method, path);
            if (tag != null) req.Headers.Add("If-Match", tag);
            if (nonce != "") req.Headers.Add("Idempotency-Key", nonce ?? Guid.NewGuid().ToString());
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await client.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            Assert.AreEqual(status, (int)res.StatusCode, $"{method} {path} {text}");
            return (text, res.Headers.ETag?.ToString());
        }

        var post = HttpMethod.Post;
        var patch = HttpMethod.Patch;
        var get = HttpMethod.Get;
        var create = Guid.NewGuid().ToString();
        const string initial = """{"name":"Agent","systemPrompt":"private","origins":["https://example.org"],"defaultModel":"haiku","lockModelFamily":true}""";
        await Send(post, "agents", 400, body: initial, nonce: "");
        var created = await Send(post, "agents", 201, body: initial, nonce: create);
        Assert.AreEqual(created, await Send(post, "agents", 201, body: initial, nonce: create));
        await Send(post, "agents", 409, body: """{"name":"another"}""", nonce: create);
        var id = JsonDocument.Parse(created.Text).RootElement.GetProperty("id").GetGuid();
        var path = $"agents/{id}";
        var first = (await Send(get, path, 200)).Tag;
        Assert.AreEqual(created.Tag, first);
        await Send(post, path + "/enable", 409, first);
        var published = await Send(post, path + "/publish", 200, first);
        const string edit = """{"appearance":{"title":"New title","welcomeMessage":""},"limits":{"attachments":{"maxFiles":2}},"allowExternalSessionId":false,"webSearchEnabled":true}""";
        await Send(patch, path + "/draft", 428, body: edit);
        foreach (var invalid in new[] { "{}", "[]", "{", """{"accountId":"b"}""", """{"enabled":true}""",
            """{"name":"a","name":"b"}""", """{"limits":{"attachments":null}}""", """{"appearance":{"fake":1}}""" })
            await Send(patch, path + "/draft", 400, published.Tag, invalid);
        await Send(patch, path + "/draft", 422, published.Tag, """{"showModelSelector":true}""");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", other.Secret);
        await Send(patch, path + "/draft", 404, published.Tag, edit);
        await Send(post, path + "/publish", 404, published.Tag);
        await Send(HttpMethod.Delete, path, 404, published.Tag);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        await Send(patch, path + "/draft", 400, published.Tag, """{"limits":{"managedDailyMonitorOnly":true,"turnsPerDay":600}}""");
        var policy = await Send(patch, path + "/draft", 200, published.Tag, """{"limits":{"managedDailyMonitorOnly":true}}""");
        var updated = await Send(patch, path + "/draft", 200, policy.Tag, edit);
        await Send(patch, path + "/draft", 412, published.Tag, edit);
        await Send(post, path + "/publish", 412, published.Tag);
        var detail = (await Send(get, path, 200)).Text;
        Assert.IsFalse(detail.Contains("private"));
        var snapshot = JsonDocument.Parse(detail).RootElement;
        Assert.AreEqual("Ask us", snapshot.GetProperty("published").GetProperty("appearance").GetProperty("title").GetString());
        Assert.AreEqual("New title", snapshot.GetProperty("draft").GetProperty("appearance").GetProperty("title").GetString());
        Assert.IsTrue((await Send(get, path + "/preview", 200)).Text.Contains("New title"));
        var publish = Guid.NewGuid().ToString();
        var live = await Send(post, path + "/publish", 200, updated.Tag, nonce: publish);
        Assert.AreEqual(live, await Send(post, path + "/publish", 200, updated.Tag, nonce: publish));
        var saved = await db.Agents.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.AreEqual("private", saved.SystemPrompt);
        Assert.AreEqual("Disabled", saved.Status);
        Assert.IsTrue(AgentLimits.FromJson(saved.LimitsJson).ManagedDailyMonitorOnly);
        Assert.IsFalse(AgentLimits.FromJson(saved.LimitsJson).HostedDailyMonitorOnly);
        Assert.AreEqual(2, AgentLimits.FromJson(saved.LimitsJson).Attachments.MaxFiles);
        Assert.AreEqual("New title", AppearanceSettings.FromJson(saved.AppearanceJson).Title);
        Assert.IsTrue(saved.LockModelFamily && saved.WebSearchEnabled && !saved.AllowExternalSessionId);
        Assert.IsTrue((await Send(get, path + "/embed", 200)).Text.Contains("example.org"));
        var changed = await Send(patch, path + "/draft", 200, live.Tag, """{"description":"discard"}""");
        var clean = await Send(post, path + "/discard", 200, changed.Tag);
        Assert.AreEqual("[]", (await Send(get, path + "/changes", 200)).Text);
        var copy = await Send(post, path + "/duplicate", 201, clean.Tag);
        Assert.AreNotEqual(created.Text, copy.Text);
        var enabled = await Send(post, path + "/enable", 200, clean.Tag);
        var disabled = await Send(post, path + "/disable", 200, enabled.Tag);
        await Send(HttpMethod.Delete, path, 204, disabled.Tag);
        await Send(get, path, 404);
        Assert.AreEqual(2, await db.ManagementEvents.CountAsync(x => x.Operation == "agent.publish"));
        Assert.IsTrue(await keys.RevokeAsync(a, key.Id, default));
        await Send(post, "agents", 401, body: initial);
    }
}
