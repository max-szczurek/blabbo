using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public class AgentPagesTests
{
    internal static Dictionary<string, string> Form(string name, string origins = "") => new()
    {
        ["Input.Name"] = name, ["Input.Description"] = "desc",
        ["Input.SystemPrompt"] = "Be brief.", ["Input.DefaultFamily"] = "Sonnet", ["Input.MaxOutputTokens"] = "4096",
        ["Input.AllowHaiku"] = "true", ["Input.AllowSonnet"] = "true", ["Input.AllowOpus"] = "true",
        ["Input.Title"] = "Ask us", ["Input.PrimaryColor"] = "#4F46E5", ["Input.TextOnPrimary"] = "#FFFFFF", ["Input.PanelBackground"] = "#FFFFFF",
        ["Input.IconPreset"] = "chat", ["Input.Position"] = "bottom-right", ["Input.PanelWidth"] = "380", ["Input.PanelHeight"] = "600",
        ["Input.WelcomeMessage"] = "Hi", ["Input.Placeholder"] = "Type", ["Input.OriginsText"] = origins,
        ["Input.TurnsPerSessionPerHour"] = "30", ["Input.TurnsPerIpPerHour"] = "60", ["Input.TurnsPerDay"] = "500", ["Input.MaxMessageChars"] = "4000",
    };

    [TestMethod]
    public async Task FamilyLockStaysPrivateUntilPublishedAndCopiesToDuplicate()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        var secret = WebHelpers.NewSecret();
        try
        {
            await using var factory = WebHelpers.Factory(secret, email);
            var owner = factory.NewClient();
            await WebHelpers.LoginAsync(owner, email, secret);
            var create = await WebHelpers.PostAsync(owner, "/Agents/Edit",
                WebHelpers.Token(await owner.GetStringAsync("/Agents/Edit")), Form("Model lock", "https://example.com"));
            var id = Guid.Parse(Regex.Match(create.Headers.Location!.ToString(), "[0-9a-f-]{36}").Value);
            var url = $"/Agents/Edit/{id}";
            var editor = await owner.GetStringAsync(url);
            await Publish(editor);

            editor = await owner.GetStringAsync(url);
            var draft = Form("Model lock", "https://example.com");
            draft["Input.ConcurrencyStamp"] = Revision(editor);
            draft["Input.DefaultFamily"] = "Haiku";
            draft["Input.LockModelFamily"] = "true";
            draft["Input.SystemPrompt"] = "";
            draft["Input.ManagedDailyMonitorOnly"] = "true";
            var denied = await WebHelpers.PostAsync(owner, url, WebHelpers.Token(editor), draft);
            var review = await denied.Content.ReadAsStringAsync();
            StringAssert.Contains(review, "confirm extra Blabbo-managed turns");
            StringAssert.Contains(review, "Input.ConfirmManagedOverage");
            Assert.IsFalse(editor.Contains("Input.ConfirmManagedOverage"));
            draft["Input.ConfirmManagedOverage"] = "true";
            var save = await WebHelpers.PostAsync(owner, url, WebHelpers.Token(editor), draft);
            Assert.AreEqual(HttpStatusCode.Redirect, save.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                var limits = await db.Agents.Where(a => a.DraftOfId == id && a.DeletedUtc == null).Select(a => a.LimitsJson).SingleAsync();
                Assert.IsTrue(Blabbo.Core.Services.AgentLimits.FromJson(limits).ManagedDailyMonitorOnly);
                Assert.IsFalse(await db.Agents.Where(a => a.Id == id).Select(a => a.LockModelFamily).SingleAsync());
                Assert.IsTrue(await db.Agents.Where(a => a.DraftOfId == id && a.DeletedUtc == null)
                    .Select(a => a.LockModelFamily).SingleAsync());
            }

            await Publish(await owner.GetStringAsync(url));
            var home = await owner.GetStringAsync("/");
            var duplicate = await WebHelpers.PostAsync(owner, $"/?handler=Duplicate&id={id}", WebHelpers.Token(home));
            Assert.AreEqual(HttpStatusCode.Redirect, duplicate.StatusCode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                var published = await db.Agents.AsNoTracking().SingleAsync(a => a.Id == id);
                var copy = await db.Agents.AsNoTracking().SingleAsync(a => a.AccountId == published.AccountId && a.Id != id
                    && a.DeletedUtc == null);
                foreach (var agent in new[] { published, copy })
                {
                    Assert.IsTrue(agent.LockModelFamily);
                    Assert.IsFalse(agent.ShowModelSelector);
                    Assert.AreEqual("haiku", agent.DefaultModelFamily);
                }
            }

            async Task Publish(string page)
            {
                var result = await WebHelpers.PostAsync(owner, url + "?handler=Publish", WebHelpers.Token(page),
                    new() { ["Input.ConcurrencyStamp"] = Revision(page) });
                Assert.AreEqual(HttpStatusCode.Redirect, result.StatusCode);
            }
        }
        finally { await TestDb.DeleteUserAsync(email); }
    }

    [TestMethod]
    public async Task CreateEditDuplicateToggleDelete_Workflow()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        var secret = WebHelpers.NewSecret();
        try
        {
            await using var f = WebHelpers.Factory(secret, email);
            var c = f.NewClient();
            await WebHelpers.LoginAsync(c, email, secret);

            var home = await c.GetStringAsync("/");
            StringAssert.Contains(home, "empty-state");

            var form = await c.GetStringAsync("/Agents/Edit");
            var create = await WebHelpers.PostAsync(c, "/Agents/Edit", WebHelpers.Token(form), Form("Page bot", "https://a.example.com\nhttp://localhost:3000"));
            Assert.AreEqual(HttpStatusCode.Redirect, create.StatusCode);
            var editUrl = create.Headers.Location!.ToString();
            StringAssert.Contains(editUrl, "/Agents/Edit/");

            var edit = await c.GetStringAsync(editUrl);
            StringAssert.Contains(edit, "Page bot");
            StringAssert.Contains(edit, "https://a.example.com");
            StringAssert.Contains(edit, "Draft saved.");

            var changed = Form("Renamed bot", "https://b.example.com");
            changed["Input.ConcurrencyStamp"] = Revision(edit);
            var save = await WebHelpers.PostAsync(c, editUrl, WebHelpers.Token(edit), changed);
            Assert.AreEqual(HttpStatusCode.Redirect, save.StatusCode);

            home = await c.GetStringAsync("/");
            StringAssert.Contains(home, "Renamed bot");
            var id = System.Text.RegularExpressions.Regex.Match(home, "data-agent-id=\"([0-9a-f-]{36})\"").Groups[1].Value;

            var dup = await WebHelpers.PostAsync(c, $"/?handler=Duplicate&id={id}", WebHelpers.Token(home));
            Assert.AreEqual(HttpStatusCode.Redirect, dup.StatusCode);
            home = await c.GetStringAsync("/");
            StringAssert.Contains(home, "Copy of Renamed bot");

            var toggle = await WebHelpers.PostAsync(c, $"/?handler=Toggle&id={id}&enable=false", WebHelpers.Token(home));
            Assert.AreEqual(HttpStatusCode.Redirect, toggle.StatusCode);

            var del = await WebHelpers.PostAsync(c, $"/?handler=Delete&id={id}", WebHelpers.Token(await c.GetStringAsync("/")));
            Assert.AreEqual(HttpStatusCode.Redirect, del.StatusCode);
            home = await c.GetStringAsync("/");
            Assert.IsFalse(home.Contains(">Renamed bot<"));
            StringAssert.Contains(home, "Copy of Renamed bot");
            Assert.AreEqual(HttpStatusCode.NotFound, (await c.GetAsync($"/Agents/Edit/{id}")).StatusCode);
        }
        finally { await TestDb.DeleteUserAsync(email); }
    }

    [TestMethod]
    public async Task PublishKeepsExistingEmbedAndIsolatesDraftSettings()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        var secret = WebHelpers.NewSecret();
        try
        {
            await using var factory = WebHelpers.Factory(secret, email);
            var owner = factory.NewClient();
            var visitor = factory.NewClient();
            await WebHelpers.LoginAsync(owner, email, secret);
            var create = await WebHelpers.PostAsync(owner, "/Agents/Edit",
                WebHelpers.Token(await owner.GetStringAsync("/Agents/Edit")), Form("Published name", "https://example.com"));
            var id = Regex.Match(create.Headers.Location!.ToString(), "[0-9a-f-]{36}").Value;
            var url = $"/Agents/Edit/{id}";
            var browserConfig = $"/api/widget/v1/agents/{id}/config";
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(browserConfig)).StatusCode);

            var editor = await owner.GetStringAsync(url);
            await Publish(editor);
            var home = await owner.GetStringAsync("/");
            var enable = await WebHelpers.PostAsync(owner, $"/?handler=Toggle&id={id}&enable=true", WebHelpers.Token(home));
            Assert.AreEqual(HttpStatusCode.Redirect, enable.StatusCode);
            StringAssert.Contains(await visitor.GetStringAsync(browserConfig), "Published name");

            editor = await owner.GetStringAsync(url);
            var revisions = Form("Private name", "https://new.example.com");
            revisions["Input.ConcurrencyStamp"] = Revision(editor);
            var saved = await WebHelpers.PostAsync(owner, url, WebHelpers.Token(editor), revisions);
            Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode);
            StringAssert.Contains(await visitor.GetStringAsync(browserConfig), "Published name");
            var stale = await WebHelpers.PostAsync(owner, url, WebHelpers.Token(editor), revisions);
            StringAssert.Contains(await stale.Content.ReadAsStringAsync(), "changed elsewhere");

            var preview = await owner.GetStringAsync($"/Agents/Preview/{id}");
            var mint = await WebHelpers.PostAsync(owner, $"/Agents/Preview/{id}?handler=Session", WebHelpers.Token(preview));
            using var json = JsonDocument.Parse(await mint.Content.ReadAsStringAsync());
            var draftId = json.RootElement.GetProperty("agentId").GetGuid();
            Assert.AreNotEqual(Guid.Parse(id), draftId);
            var draftConfig = $"/api/widget/v1/agents/{draftId}/config";
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(draftConfig)).StatusCode);
            using var request = new HttpRequestMessage(HttpMethod.Get, draftConfig);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("token").GetString());
            StringAssert.Contains(await (await owner.SendAsync(request)).Content.ReadAsStringAsync(), "Private name");

            await Publish(await owner.GetStringAsync(url));
            StringAssert.Contains(await visitor.GetStringAsync(browserConfig), "Private name");
            Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(draftConfig)).StatusCode);

            async Task Publish(string page)
            {
                var response = await WebHelpers.PostAsync(owner, url + "?handler=Publish", WebHelpers.Token(page),
                    new() { ["Input.ConcurrencyStamp"] = Revision(page) });
                Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
                StringAssert.Contains(await owner.GetStringAsync(url), "Changes published.");
            }
        }
        finally { await TestDb.DeleteUserAsync(email); }
    }

    internal static string Revision(string page) =>
        System.Net.WebUtility.HtmlDecode(Regex.Match(page, "name=\"Input.ConcurrencyStamp\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);

    [TestMethod]
    public async Task InvalidForm_ShowsErrorsAndKeepsInput()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        var secret = WebHelpers.NewSecret();
        try
        {
            await using var f = WebHelpers.Factory(secret, email);
            var c = f.NewClient();
            await WebHelpers.LoginAsync(c, email, secret);
            var form = await c.GetStringAsync("/Agents/Edit");
            var bad = Form("Bad bot", "https://example.com/path");
            bad["Input.PrimaryColor"] = "red";
            var r = await WebHelpers.PostAsync(c, "/Agents/Edit", WebHelpers.Token(form), bad);
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            var html = await r.Content.ReadAsStringAsync();
            StringAssert.Contains(html, "id=\"errors\"");
            StringAssert.Contains(html, "cannot have a path");
            StringAssert.Contains(html, "#RRGGBB");
            StringAssert.Contains(html, "Bad bot");
            Assert.IsFalse((await c.GetStringAsync("/")).Contains("Bad bot"));
        }
        finally { await TestDb.DeleteUserAsync(email); }
    }

    [TestMethod]
    public async Task OtherUser_Gets404OnEveryAgentRoute()
    {
        TestDb.RequireSql();
        var owner = TestDb.NewTestEmail();
        var intruder = TestDb.NewTestEmail();
        var secret = WebHelpers.NewSecret();
        try
        {
            await using var f = WebHelpers.Factory(secret, owner, intruder);
            var a = f.NewClient();
            await WebHelpers.LoginAsync(a, owner, secret);
            var create = await WebHelpers.PostAsync(a, "/Agents/Edit", WebHelpers.Token(await a.GetStringAsync("/Agents/Edit")), Form("Owner bot", "https://a.example.com"));
            var id = create.Headers.Location!.ToString().Split('/').Last().Split('?')[0];

            var b = f.NewClient();
            await WebHelpers.LoginAsync(b, intruder, secret);
            var token = WebHelpers.Token(await b.GetStringAsync("/Settings"));

            Assert.AreEqual(HttpStatusCode.NotFound, (await b.GetAsync($"/Agents/Edit/{id}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await WebHelpers.PostAsync(b, $"/Agents/Edit/{id}", token, Form("hijacked"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await WebHelpers.PostAsync(b, $"/?handler=Duplicate&id={id}", token)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await WebHelpers.PostAsync(b, $"/?handler=Toggle&id={id}&enable=false", token)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await WebHelpers.PostAsync(b, $"/?handler=Delete&id={id}", token)).StatusCode);
            Assert.IsFalse((await b.GetStringAsync("/")).Contains("Owner bot"));

            StringAssert.Contains(await a.GetStringAsync($"/Agents/Edit/{id}"), "Owner bot");
        }
        finally { await TestDb.DeleteUserAsync(owner); await TestDb.DeleteUserAsync(intruder); }
    }

    [TestMethod]
    public async Task AgentRoutes_RequireSignIn()
    {
        TestDb.RequireSql();
        await using var f = WebHelpers.Factory(WebHelpers.NewSecret(), "x@blabbo.test");
        var c = f.NewClient();
        foreach (var url in new[] { "/", "/Agents/Edit", $"/Agents/Edit/{Guid.NewGuid()}" })
            Assert.AreEqual(HttpStatusCode.Redirect, (await c.GetAsync(url)).StatusCode, url);
    }
}
