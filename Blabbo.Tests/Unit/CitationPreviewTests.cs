using Blabbo.Core.Knowledge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class CitationPreviewTests
{
    private const string Repo = "https://github.com/max-szczurek/blabbo";
    private const string Header = "files navigation README More items";

    [TestMethod]
    public void RemovesRepositoryNavigationBeforeTruncating()
    {
        var body = "Blabbo Embed a Claude assistant " + new string('a', 310);
        Assert.AreEqual(body[..300], KnowledgeResponseService.CitationPreview(Repo, Header + " " + body));
        Assert.AreEqual("Blabbo", KnowledgeResponseService.CitationPreview(Repo,
            " Repository files\nnavigation  README More items\tBlabbo"));
        Assert.AreEqual("", KnowledgeResponseService.CitationPreview(Repo, Header));
    }

    [TestMethod]
    public void PreservesOtherSourcesAndOrdinaryProse()
    {
        foreach (var url in new[] { "", "https://github.com.example.org/docs", "https://example.com" })
            Assert.AreEqual(Header, KnowledgeResponseService.CitationPreview(url, Header));
        foreach (var text in new[] { "README More items", "See " + Header, Header + "ized" })
            Assert.AreEqual(text, KnowledgeResponseService.CitationPreview(Repo, text));
    }
}
