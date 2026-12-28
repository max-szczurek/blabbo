using System.Net;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeChecklistTests
{
    [TestMethod]
    public async Task ChecklistFollowsSavedApprovalAndPublishedWidgetRequiresTheAllowedOrigin()
    {
        TestDb.RequireSql();
        await using var account = await AccountHarness.StartAsync();
        var secret = WebHelpers.NewSecret();
        await using var factory = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = account.Email,
            ["BLABBO_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/x"
        }, services =>
        {
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper>(new LocalKeyWrapper());
            services.RemoveAll<IAnthropicModelsClient>();
            services.AddSingleton<IAnthropicModelsClient>(new FakeModelsClient());
            services.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve", PilotAccounts = [account.AccountId],
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an"
            });
        });
        using var owner = factory.NewClient();
        using var visitor = factory.NewClient();
        await WebHelpers.LoginAsync(owner, account.Email, secret);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.IsTrue((await scope.ServiceProvider.GetRequiredService<IAnthropicCredentialService>()
                .SaveKeyAsync(account.AccountId, "sk-ant-api03-CHECKLISTTEST-aaaaaaaaaaaaaaaaaaaaaaaa")).Success);
        }
        using var created = await WebHelpers.PostAsync(owner, "/Agents/Edit", WebHelpers.Token(await owner.GetStringAsync("/Agents/Edit")),
            AgentPagesTests.Form("Checklist test", "http://localhost"));
        Assert.AreEqual(HttpStatusCode.Redirect, created.StatusCode);
        var edit = created.Headers.Location!.ToString().Split('?')[0];
        var agentId = Guid.Parse(edit.Split('/')[^1]);
        var publicTest = $"/widget/test/{agentId}";
        var library = new KnowledgeLibrary { AccountId = account.AccountId, Name = "Checklists" };
        var approved = new KnowledgeSource
        {
            Kind = KnowledgeSource.Document, DocumentName = "Shared.md", DocumentKey = "fixture/shared.md", DocumentState = "Stored",
            DataSourceId = "SOURCE0001", LastSuccessfulSyncUtc = DateTime.UtcNow
        };
        library.Sources.Add(approved);
        library.Sources.Add(new()
        {
            Kind = KnowledgeSource.Document, DocumentName = "Private.md", DocumentKey = "fixture/private.md", DocumentState = "Stored",
            DataSourceId = "SOURCE0002", LastSuccessfulSyncUtc = DateTime.UtcNow
        });

        try
        {
            await CheckStep("Add a source or check indexing");
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(publicTest)).StatusCode);
            library.State = "Ready";
            library.KnowledgeBaseId = "LIBRARY001";
            account.Db.KnowledgeLibraries.Add(library);
            await account.Db.SaveChangesAsync();
            await CheckStep("Select Checklists and save");
            await SaveKnowledge();
            StringAssert.Contains(await owner.GetStringAsync("/Knowledge"), $"id=\"library-{library.Id}\"");

            await CheckStep("Choose sources for visitors and save to draft");
            var editor = await owner.GetStringAsync(edit);
            StringAssert.Contains(editor, "Allow visitors to use Shared.md");
            Assert.IsTrue(editor.Contains("Allow visitors to use Private.md"));
            await SaveKnowledge(new KnowledgeSourceApproval(approved.Id, approved.ApprovalVersion));
            await CheckStep("Review and publish the draft");
            await WebHelpers.PublishAgentDraftAsync(owner, agentId);
            await CheckStep("Enable the agent from its dashboard card");
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(publicTest)).StatusCode);
            using var toggled = await WebHelpers.PostAsync(owner, $"/?handler=Toggle&id={agentId}&enable=true",
                WebHelpers.Token(await owner.GetStringAsync("/")));
            Assert.AreEqual(HttpStatusCode.Redirect, toggled.StatusCode);

            await CheckStep("Open the published widget");
            var page = await visitor.GetStringAsync(publicTest);
            StringAssert.Contains(page, "src=\"/widget/v1/blabbo.js\"");
            StringAssert.Contains(page, "data-mode=\"fullscreen\"");
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync($"https://other.example.com{publicTest}")).StatusCode);

            var manage = await owner.GetStringAsync("/Knowledge");
            StringAssert.Contains(manage, "Withdraw visitor access everywhere");
            Assert.IsFalse(manage.Contains("Allow selection for visitors"));
            foreach (var label in new[] { "Remove document", "Delete library" })
            {
                var review = manage.Split($"<summary>{label}</summary>")[1].Split("</details>")[0];
                StringAssert.Contains(review, "Affected agents (draft or published): Checklist test");
                StringAssert.Contains(review, "name=\"confirm\"");
            }
            StringAssert.Contains(manage, "Agents losing approval for this source: Checklist test");
            await account.Db.Entry(approved).ReloadAsync();
            using var withdrawal = await WebHelpers.PostAsync(owner, "/Knowledge?handler=Withdraw",
                WebHelpers.Token(manage), new() { ["libraryId"] = library.Id.ToString(), ["sourceId"] = approved.Id.ToString(),
                    ["version"] = approved.ApprovalVersion.ToString(), ["confirm"] = "true" });
            Assert.AreEqual(HttpStatusCode.Redirect, withdrawal.StatusCode);
            Assert.IsEmpty(await KnowledgeVisitorAccess.CurrentReadsAsync(account.Db,
                account.AccountId, agentId, [library.Id], default));
            await CheckStep("Review changed sources and save approvals to draft");
            // A detached draft must not hide the published agent in the deletion review.
            using var detached = await WebHelpers.PostAsync(owner, "/Knowledge?handler=Assignment",
                WebHelpers.Token(await owner.GetStringAsync("/Knowledge")), new() { ["libraryId"] = library.Id.ToString(),
                    ["agentId"] = agentId.ToString(), ["attach"] = "false" });
            Assert.AreEqual(HttpStatusCode.Redirect, detached.StatusCode);
            var publishedOnly = await owner.GetStringAsync("/Knowledge");
            StringAssert.Contains(publishedOnly, "No agents assigned.");
            StringAssert.Contains(publishedOnly, "Affected agents (draft or published): Checklist test");
        }
        finally
        {
            await account.Db.AgentKnowledgeLibraries.Where(x => x.AccountId == account.AccountId).ExecuteDeleteAsync();
            await account.Db.KnowledgeLibraries.Where(x => x.AccountId == account.AccountId).ExecuteDeleteAsync();
        }

        async Task CheckStep(string expected)
        {
            var html = await owner.GetStringAsync(edit + "?section=knowledge");
            var current = Regex.Match(html, "aria-current=\"step\"[^>]*>(.*?)</li>", RegexOptions.Singleline);
            Assert.IsTrue(current.Success, "The checklist marks the next step");
            StringAssert.Contains(current.Groups[1].Value, expected);
        }

        async Task SaveKnowledge(KnowledgeSourceApproval? approval = null)
        {
            var html = await owner.GetStringAsync(edit);
            var fields = new Dictionary<string, string>
            {
                ["Input.ConcurrencyStamp"] = AgentPagesTests.Revision(html), ["libraryIds"] = library.Id.ToString()
            };
            if (approval != null) fields["visitorSourceApprovals"] = approval.FormValue;
            using var saved = await WebHelpers.PostAsync(owner, edit + "?handler=SaveKnowledge", WebHelpers.Token(html), fields);
            Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode);
            StringAssert.Contains(await owner.GetStringAsync(edit), "Knowledge settings saved to draft.");
        }
    }
}
