using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;

namespace Blabbo.Tests.Unit;

[TestClass]
public class KnowledgeStreamingTests
{
    [TestMethod]
    public void VerifiedSectionsKeepBothRepresentationsAndCitationBoundaries()
    {
        var paragraph = string.Concat(Enumerable.Repeat("An example 👍🏽 with **formatting**. ", 18));
        var plain = "First step.\n\n" + paragraph + "Last step.";
        var display = "First step.⟦1⟧⟦2⟧\n\n" + paragraph + "Last step. ⟦1⟧";
        var reply = new KnowledgeReply(plain, display, [
            new CitationSource(1, "", "guide.md", "first", "knowledge-file"),
            new CitationSource(2, "https://example.org/", "Guide", "second", "knowledge")
        ]);

        var deltas = KnowledgeResponseService.VerifiedDeltas(reply).ToList();
        Assert.IsTrue(deltas.Count > 3);
        Assert.AreEqual(("First step.⟦1⟧⟦2⟧", "First step."), deltas[0]);
        Assert.AreEqual(plain, string.Concat(deltas.Select(d => d.Plain)));
        Assert.AreEqual(display, string.Concat(deltas.Select(d => d.Display)));
        Assert.IsFalse(deltas.Any(d => char.IsHighSurrogate(d.Display[^1])));
    }

    [TestMethod]
    public void NoEvidenceOrUnavailableReturnsOneCompleteMessage()
    {
        var text = KnowledgeResponseService.Unavailable;
        var reply = new KnowledgeReply(text, text, []);
        Assert.AreEqual((text, text), KnowledgeResponseService.VerifiedDeltas(reply).Single());
    }
}
