using System.Net;
using System.Text.RegularExpressions;
using Blabbo.Core.Security;
using Blabbo.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

[TestClass]
public class DevLoginTests
{
    private static readonly string Secret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));

    private static AppFactory Staging(string email, params (string, string)[] extra)
    {
        var s = new Dictionary<string, string?>
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = Secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = email,
        };
        foreach (var (k, v) in extra) s[k] = v;
        return new AppFactory("Staging", s, services =>
        {
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper, LocalKeyWrapper>();
        });
    }

    private static HttpRequestMessage Post(string email, string? headerSecret, string url = "/dev/login")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = email }),
        };
        if (headerSecret != null) req.Headers.Add("X-Dev-Login-Secret", headerSecret);
        return req;
    }

    [TestMethod]
    public async Task Health_IsAnonymousAndOk()
    {
        TestDb.RequireSql();
        await using var f = Staging("x@blabbo.test");
        var r = await f.NewClient().GetAsync("/health");
        Assert.AreEqual(System.Net.HttpStatusCode.OK, r.StatusCode);
    }

    [TestMethod]
    public async Task PublicHomepage_LeavesPrivatePagesAndHandlersProtected()
    {
        TestDb.RequireSql();
        await using var f = Staging("x@blabbo.test");
        var r = await f.NewClient().GetAsync("/");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, r.StatusCode);
        Assert.AreEqual("/welcome", r.Headers.Location!.ToString());
        var client = f.NewClient();
        var page = await client.GetStringAsync("/welcome");
        foreach (var item in new[] { "Get started", "/Account/Login", "data-open-help", "/Account/Email", "Hosted API" })
            StringAssert.Contains(page, item);
        foreach (var path in new[] { "/Settings", "/Agents/Edit", "/Knowledge", "/Index" })
        {
            var redirect = await client.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.Redirect, redirect.StatusCode);
            StringAssert.Contains(redirect.Headers.Location!.ToString(), "/Account/Login?ReturnUrl=");
        }
        var post = await client.PostAsync("/?handler=View", null);
        StringAssert.Contains(post.Headers.Location!.ToString(), "/Account/Login");
    }

    [TestMethod]
    public async Task PublicGuides_RenderOnlyBundledDocuments()
    {
        TestDb.RequireSql();
        await using var f = Staging("reader@blabbo.test");
        var client = f.NewClient();
        var sitemap = System.Xml.Linq.XDocument.Parse(await client.GetStringAsync("/sitemap.xml"));
        var links = sitemap.Descendants().Where(x => x.Name.LocalName == "loc").Select(x => x.Value).ToList();
        foreach (var guide in Blabbo.Web.Pages.DocsModel.Guides)
        {
            var html = await client.GetStringAsync(guide.Path);
            StringAssert.Contains(html, "class=\"guide\"");
            StringAssert.Contains(html, "<h1");
            StringAssert.Contains(html, $"rel=\"canonical\" href=\"https://blabbo.dev{guide.Path}\"");
            CollectionAssert.Contains(links, "https://blabbo.dev" + guide.Path);
        }
        var manual = await client.GetStringAsync("/docs");
        StringAssert.Contains(manual, "id=\"embed-chat-on-a-website\"");
        StringAssert.Contains(manual, "href=\"/docs/hosted\"");
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/docs/appsettings.json")).StatusCode);
        StringAssert.Contains(await client.GetStringAsync("/robots.txt"), "sitemap.xml");
    }

    [TestMethod]
    public async Task Production_DevLoginReturns404EvenWithSecret()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        await using var f = new AppFactory("Production", new() { ["BLABBO_DEV_LOGIN_SECRET"] = Secret, ["BLABBO_DEV_LOGIN_EMAILS"] = email });
        var c = f.NewClient();
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await c.GetAsync("/dev/login")).StatusCode);
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await c.SendAsync(Post(email, Secret))).StatusCode);
        Assert.AreEqual(0, await TestDb.CountUsersAsync(email));
    }

    [TestMethod]
    public async Task WithoutSecret_DevLoginReturns404()
    {
        TestDb.RequireSql();
        await using var f = new AppFactory("Staging", new() { ["BLABBO_DEV_LOGIN_SECRET"] = "", ["BLABBO_DEV_LOGIN_EMAILS"] = "" });
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await f.NewClient().GetAsync("/dev/login")).StatusCode);
    }

    [TestMethod]
    public async Task KillSwitch_Returns404()
    {
        TestDb.RequireSql();
        await using var f = Staging("x@blabbo.test", ("Blabbo:DevLogin:Disabled", "true"));
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await f.NewClient().GetAsync("/dev/login")).StatusCode);
    }

    [TestMethod]
    public async Task CorrectSecret_SignsInProvisionsAccountAndShowsBanner()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        try
        {
            await using var f = Staging(email);
            var c = f.NewClient();
            var form = await (await c.GetAsync("/dev/login")).Content.ReadAsStringAsync();
            StringAssert.Contains(form, email);
            StringAssert.Contains(form, "DEV LOGIN ACTIVE");

            var r = await c.SendAsync(Post(email, Secret));
            Assert.AreEqual(System.Net.HttpStatusCode.Redirect, r.StatusCode);

            StringAssert.Contains(await c.GetStringAsync("/welcome"), "Open workspace");
            var home = await c.GetAsync("/");
            Assert.AreEqual(System.Net.HttpStatusCode.OK, home.StatusCode);
            var html = await home.Content.ReadAsStringAsync();
            StringAssert.Contains(html, email);
            StringAssert.Contains(html, "DEV LOGIN ACTIVE");
            Assert.AreEqual(1, await TestDb.CountAccountsAsync(email));

            await c.SendAsync(Post(email, Secret));
            Assert.AreEqual(1, await TestDb.CountAccountsAsync(email), "sign-in is idempotent");

            html = await (await c.GetAsync("/")).Content.ReadAsStringAsync();
            var logoutForm = Regex.Match(html, "<form\\b[^>]*action=\"/Account/Logout\"[\\s\\S]*?</form>");
            Assert.IsTrue(logoutForm.Success, "sign-out form missing");
            var token = Regex.Match(logoutForm.Value, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            Assert.IsTrue(token.Success, "sign-out form is missing an antiforgery token");
            var logout = await c.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/Account/Logout")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token.Groups[1].Value }),
            });
            Assert.AreEqual(HttpStatusCode.Redirect, logout.StatusCode);
            StringAssert.Contains(logout.Headers.Location!.ToString(), "/Account/Login");
            var after = await c.GetAsync("/");
            Assert.AreEqual(HttpStatusCode.Redirect, after.StatusCode);
            Assert.AreEqual("/welcome", after.Headers.Location!.ToString());
        }
        finally { await TestDb.DeleteUserAsync(email); }
    }

    [TestMethod]
    public async Task WrongSecret_OrUnlistedEmail_IsRefusedAndCreatesNothing()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        var other = TestDb.NewTestEmail();
        await using var f = Staging(email);
        var c = f.NewClient();
        Assert.AreEqual(System.Net.HttpStatusCode.Unauthorized, (await c.SendAsync(Post(email, "wrong"))).StatusCode);
        Assert.AreEqual(System.Net.HttpStatusCode.Unauthorized, (await c.SendAsync(Post(other, Secret))).StatusCode);
        Assert.AreEqual(0, await TestDb.CountUsersAsync(email));
        Assert.AreEqual(0, await TestDb.CountUsersAsync(other));
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, (await c.GetAsync("/")).StatusCode);
    }

    [TestMethod]
    public async Task SecretInQueryString_IsNotAccepted()
    {
        TestDb.RequireSql();
        var email = TestDb.NewTestEmail();
        await using var f = Staging(email);
        var c = f.NewClient();
        var r = await c.SendAsync(Post(email, null, $"/dev/login?secret={Uri.EscapeDataString(Secret)}"));
        Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, r.StatusCode);
        Assert.AreEqual(0, await TestDb.CountUsersAsync(email));
    }

    [TestMethod]
    public async Task RepeatedFailures_AreRateLimited()
    {
        TestDb.RequireSql();
        await using var f = Staging(TestDb.NewTestEmail());
        var c = f.NewClient();
        var last = System.Net.HttpStatusCode.OK;
        for (var i = 0; i < 12; i++) last = (await c.SendAsync(Post("nobody@blabbo.test", "wrong"))).StatusCode;
        Assert.AreEqual(System.Net.HttpStatusCode.TooManyRequests, last);
    }
}
