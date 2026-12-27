using Blabbo.Web.Help;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class HelpNavigationTests
{
    [TestMethod]
    public async Task RoutesResolveAgainstRealPagesAndRespectContext()
    {
        // Load the web assembly's compiled Razor routes without starting database or provider services.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(BlabboSitemap).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorPages();
        await using var app = builder.Build();
        app.MapRazorPages();
        await app.StartAsync();
        var links = app.Services.GetRequiredService<LinkGenerator>();
        var id = Guid.NewGuid();
        var editor = BlabboSitemap.Build(links, true, true, true, true, id, true).ToDictionary(x => x.Key);
        foreach (var section in new[] { "model", "knowledge", "instructions", "general", "appearance",
            "attachments", "web-search", "embed-security", "session-ids", "skills", "publish-box" })
            Assert.AreEqual($"/Agents/Edit/{id}#{section}", editor["agent." + section].Href);
        foreach (var page in new[] { "Embed", "Tools", "Preview", "Transcripts" })
            Assert.AreEqual($"/Agents/{page}/{id}", editor["agent." + page.ToLowerInvariant()].Href);
        foreach (var key in new[] { "website", "link", "paste", "upload" })
            Assert.AreEqual($"/Agents/Edit/{id}#add-knowledge", editor[key].Href);
        Assert.AreEqual("/Knowledge#help-visibility", editor["visibility"].Href);
        Assert.AreEqual("/Settings", editor["settings"].Href);
        Assert.AreEqual("/Account/Security", editor["security"].Href);
        Assert.IsTrue(editor.Values.All(x => x.Href?.StartsWith('/') == true && !x.Href.Contains("handler=")));

        var dashboard = BlabboSitemap.Build(links, true, false, false, false, null, false).ToDictionary(x => x.Key);
        Assert.AreEqual("/#choose-model", dashboard["agent.model"].Href);
        Assert.IsNull(dashboard["knowledge"].Href);
        Assert.IsFalse(dashboard.ContainsKey("security"));
        Assert.IsFalse(dashboard.ContainsKey("agent.knowledge"));
        Assert.IsFalse(dashboard.ContainsKey("agent.publish-box"));
        var restricted = BlabboSitemap.Build(links, true, true, true, false, id, false);
        Assert.IsFalse(restricted.Any(x => x.Key == "upload"));

        var guest = BlabboSitemap.Build(links, false, false, false, false, id, true).ToDictionary(x => x.Key);
        Assert.IsFalse(guest.Values.Any(x => x.Href?.Contains(id.ToString()) == true));
        Assert.AreEqual("/Account/Login?returnUrl=/Knowledge#help-upload", Uri.UnescapeDataString(guest["upload"].Href!));
        Assert.AreEqual("/privacy", guest["privacy"].Href);
        Assert.AreEqual("/Account/Email?mode=reset", guest["recover"].Href);
        Assert.AreEqual("/help/user-manual.md", guest["manual"].Href);
    }
}
