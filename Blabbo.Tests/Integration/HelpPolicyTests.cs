using Blabbo.Tests.Infrastructure;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class HelpPolicyTests
{
    [TestMethod]
    public async Task AnonymousVisitorsAndHelpSeeTheSamePolicyText()
    {
        TestDb.RequireSql();
        await using var app = new AppFactory("Staging");
        using var client = app.NewClient();
        var manual = await client.GetStringAsync("/help/user-manual.md");
        foreach (var (page, phrase) in new[]
        {
            ("/privacy", "Authorized Blabbo operators may access"),
            ("/terms", "may incur charges on your accounts")
        })
        {
            var html = await client.GetStringAsync(page);
            StringAssert.Contains(html, phrase);
            StringAssert.Contains(manual, phrase);
        }
    }
}
