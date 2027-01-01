using System.Net;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Pages.Agents;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

public sealed partial class KnowledgePreviewTests
{
    [TestMethod]
    public void SourcePerformanceNeedsReliableIdentityAndEnoughSelections()
    {
        var week = TimeSpan.FromDays(7);
        Assert.IsFalse(SourcePerformanceModel.RarelyCited(19, 0, week));
        Assert.IsFalse(SourcePerformanceModel.RarelyCited(20, 2, week));
        Assert.IsFalse(SourcePerformanceModel.RarelyCited(20, 1, week.Add(TimeSpan.FromSeconds(-1))));
        Assert.IsTrue(SourcePerformanceModel.RarelyCited(20, 1, week));
        var ambiguous = new KnowledgeHit("same passage", "https://docs.example.com/a/b");
        var detail = new KnowledgeInspection();
        detail.Evidence([ambiguous], [ambiguous]);
        Assert.IsNull(detail.Retrieved);
        Assert.IsNull(detail.Selected);
        Assert.IsNull(JsonSerializer.Deserialize<KnowledgeInspection>("{}")!.Cited);
    }

    [TestMethod]
    public async Task SourcePerformanceSeparatesVersionsApprovalsAndPrivateTraffic()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        await using var b = await AccountHarness.StartAsync();
        var db = a.Db;
        var agent = new Agent { AccountId = a.AccountId, Name = "Reporting", Status = "Enabled" };
        var library = Library(a.AccountId, "Reference", "https://docs.example.com/a", Guid.NewGuid().ToString("N")[..10]);
        var first = library.Sources.Single();
        var second = new KnowledgeSource { SeedUrl = first.SeedUrl + "/b", VisitorEligible = true,
            PermissionConfirmedUtc = DateTime.UtcNow, DataSourceId = "SOURCE0002", LastSuccessfulSyncUtc = DateTime.UtcNow };
        library.Sources.Add(second);
        db.AddRange(agent, library);
        await db.SaveChangesAsync();
        var grant = new KnowledgeSourceGrant(first.Id, first.ApprovalVersion, Guid.NewGuid(), null);
        var link = new AgentKnowledgeLibrary { AccountId = a.AccountId, AgentId = agent.Id, LibraryId = library.Id,
            VisitorSourceGrantsJson = JsonSerializer.Serialize(new[] { grant }) };
        db.Add(link);
        await db.SaveChangesAsync();
        try
        {
            var secret = WebHelpers.NewSecret();
            AppFactory Factory(bool enabled = true) => new("Staging", new()
            {
                ["BLABBO_DEV_LOGIN_SECRET"] = secret, ["BLABBO_DEV_LOGIN_EMAILS"] = $"{a.Email},{b.Email}",
                ["BLABBO_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/x",
                ["Blabbo:Analytics:SourcePerformance"] = enabled.ToString()
            }, s => s.AddSingleton(new KnowledgeOptions { AwsAccountId = "123456789012",
                ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve", PilotAccounts = [a.AccountId,b.AccountId] }));
            await using var factory = Factory();
            var client = factory.NewClient();
            var path = $"/Agents/SourcePerformance/{agent.Id}";
            Assert.AreEqual(HttpStatusCode.Redirect, (await client.GetAsync(path)).StatusCode);
            await WebHelpers.LoginAsync(client, b.Email, secret);
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
            client = factory.NewClient();
            await WebHelpers.LoginAsync(client, a.Email, secret);
            var writer = factory.Services.GetRequiredService<DiagnosticWriter>();
            var url = second.SeedUrl;
            var visible = new KnowledgeHit("shared", url, SourceId: first.Id)
                { Read = new(library.Id, null, grant.GrantId, first.Id, first.ApprovalVersion) };
            var one = visible with { Read = null, PreviewSource = visible.Read! with { VisitorGrantId = null } };
            var two = new KnowledgeHit("other", url, SourceId: second.Id)
                { PreviewSource = new(library.Id, null, null, second.Id, second.ApprovalVersion) };
            void Record(string mode, KnowledgeHit hit, params KnowledgeHit[] others)
            {
                var trace = new ResponseTrace(writer, agent, Guid.NewGuid(), mode) { Inspection = new() };
                trace.Data.Searches = 1;
                trace.Data.Hits = 2 + others.Length;
                trace.Data.Selected = 1 + others.Length;
                trace.Data.Citations = 1;
                trace.Inspection.Evidence([hit, hit, ..others], [hit, ..others]);
                trace.Inspection.Focus([hit]);
                trace.Knowledge(new("Answer", "Answer", [new CitationSource(1, url, "Title", "") { KnowledgeSourceId = hit.SourceId }]));
                trace.Finish(0);
            }
            Record("Host-managed", visible);
            Record("Published test", visible);
            Record("Draft test", two, one);
            for (var i = 0; i < 50 && await db.TurnDiagnostics.CountAsync(t => t.AgentId == agent.Id) < 3; i++)
                await Task.Delay(100);
            var page = await client.GetStringAsync(path);
            var sources = await factory.AskAsync(a.AccountId, agent.Id, "Which sources were cited most?");
            Assert.AreEqual(path + "?traffic=visitors", sources.Path);
            StringAssert.Contains(sources.Text, "1 cited / 1 selected / 1 retrieved");
            Assert.IsFalse(sources.Text.Contains("example.com a b"));
            StringAssert.Contains(page, "Retrieved<strong>1");
            StringAssert.Contains(page, "Cited<strong>1");
            Assert.IsFalse(page.Contains("docs.example.com/a/b"));
            StringAssert.Contains(await client.GetStringAsync(path + "?traffic=published"), "Cited<strong>1");
            var preview = path + "?traffic=preview";
            page = await client.GetStringAsync(preview);
            StringAssert.Contains(page, "docs.example.com/a/b");
            StringAssert.Contains(page, "Cited<strong>0");
            StringAssert.Contains(page, "Cited<strong>1");
            link.VisitorSourceGrantsJson = null;
            db.RemoveRange(first, second);
            KnowledgeSource Document(string id) => new()
            {
                DocumentName = "same.md", DocumentKey = $"fixtures/{id}", DocumentState = "Stored",
                Kind = KnowledgeSource.Document, DataSourceId = id, LastSuccessfulSyncUtc = DateTime.UtcNow,
                PermissionConfirmedUtc = DateTime.UtcNow
            };
            var left = Document("SOURCE0003");
            var right = Document("SOURCE0004");
            library.Sources.AddRange([left, right]);
            await db.SaveChangesAsync();
            StringAssert.Contains(await client.GetStringAsync(path), "No observations");
            KnowledgeHit FileHit(KnowledgeSource s) => new("excerpt", "", s.Id, s.DocumentName, s.Id)
                { PreviewSource = new(library.Id, null, null, s.Id, s.ApprovalVersion) };
            Record("Preview", FileHit(left), FileHit(right));
            for (var i = 0; i < 50 && await db.TurnDiagnostics.CountAsync(t => t.AgentId == agent.Id) < 4; i++)
                await Task.Delay(100);
            page = await client.GetStringAsync(preview);
            Assert.IsFalse(page.Contains("docs.example.com"));
            foreach (var source in new[] { left, right })
                StringAssert.Contains(page, source.Id.ToString("N")[^8..]);
            left.ApprovalVersion++;
            left.DocumentName = "replacement.md";
            db.Remove(right);
            await db.SaveChangesAsync();
            page = await client.GetStringAsync(preview);
            StringAssert.Contains(page, "No observations");
            Assert.IsFalse(page.Contains("same.md") || page.Contains("replacement.md"));
            await using var off = Factory(false);
            client = off.NewClient();
            await WebHelpers.LoginAsync(client, a.Email, secret);
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        }
        finally
        {
            await db.AgentKnowledgeLibraries.Where(l => l.AccountId == a.AccountId).ExecuteDeleteAsync();
            await db.KnowledgeLibraries.Where(l => l.AccountId == a.AccountId).ExecuteDeleteAsync();
        }
    }
}
