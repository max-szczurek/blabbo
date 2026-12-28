using Blabbo.Core.Knowledge;

namespace Blabbo.Tests.Unit;

[TestClass]
public class KnowledgeExcerptTests
{
    [TestMethod]
    public void RelevantInstructionsCanBeNearTheEndOfALongBedrockPassage()
    {
        var passage = string.Concat(Enumerable.Repeat("General configuration guidance. ", 220))
            + "Open Model options. Enable Use only the default model family to keep chat on Haiku. "
            + "Clear the model pin and turn off visitor model selection.";
        var excerpt = KnowledgeExcerpt.ForQuery(passage, "How can I lock the model family to Haiku?");

        StringAssert.Contains(excerpt, "Enable Use only the default model family to keep chat on Haiku.");
        Assert.IsTrue(excerpt.Length <= 1600);
    }

    [TestMethod]
    public void ShortEvidenceIsPreservedVerbatim()
    {
        const string passage = "Reviewed copy. Select Save knowledge to draft.";
        Assert.AreEqual(passage, KnowledgeExcerpt.ForQuery(passage, "How can I save a draft?"));
    }

    [TestMethod]
    public void EvidencePreservesQualificationsOutsideTheOldWindow()
    {
        var source = Guid.NewGuid();
        var read = new KnowledgeRead(Guid.NewGuid(), null, Guid.NewGuid(), source, 2);
        var hit = new KnowledgeHit("Rotate access keys. " + new string('a', 1800) +
            " Removing a key interrupts all dependent applications.", "", source, "guide.md", source) { Read = read };
        var selected = KnowledgeExcerpt.SelectEvidence([[hit]], "How do I rotate access keys?");
        Assert.AreEqual(hit, selected.Single());
        Assert.AreEqual(read, selected.Single().Read);
    }

    [TestMethod]
    public void RepeatsCannotCrowdOutLowerRankedEvidenceOrOtherLibraries()
    {
        var source = Guid.NewGuid();
        var hit = new KnowledgeHit("A statement with a shared phrase.", "", source, "a.md", source);
        var other = new KnowledgeHit(hit.Text, "https://example.com/other", SourceId: Guid.NewGuid());
        var later = hit with { Text = "The limit is 47." };
        var first = Enumerable.Repeat(hit, 12).Append(hit with { Text = "shared phrase" }).Append(later).ToList();
        var selected = KnowledgeExcerpt.SelectEvidence([first, [other]], "What is the limit?");
        CollectionAssert.AreEqual(new[] { hit, other, later }, selected);
    }

    [TestMethod]
    public void ShortEvidenceFreesRoomForOtherPassagesWithinTheTotalBudget()
    {
        var hits = Enumerable.Range(0, 12).Select(i =>
            new KnowledgeHit(new string('x', i == 0 ? 90 : 9000), $"https://example.com/{i}")).ToList();
        var selected = KnowledgeExcerpt.SelectEvidence([hits], "unknown");
        Assert.HasCount(10, selected);
        Assert.AreEqual(90, selected[0].Text.Length);
        Assert.IsTrue(selected.Skip(1).All(x => x.Text.Length == 1990));
        Assert.AreEqual(KnowledgeExcerpt.EvidenceBudget, selected.Sum(x => x.Text.Length));
    }

    [TestMethod]
    public void DenseTextAndLongIdentifiersRemainUsableAtUnicodeBoundaries()
    {
        var text = new string('x', 1599) + "😀" + new string('y', 3000);
        var excerpt = KnowledgeExcerpt.ForQuery(text, "unrelated");
        Assert.AreEqual(1599, excerpt.Length);
        Assert.IsFalse(char.IsSurrogate(excerpt[^1]));
        Assert.IsEmpty(KnowledgeExcerpt.SelectEvidence([[], [new("  ", "")]], "missing"));
    }

    [TestMethod]
    public void SpecificAbbreviatedWorkflowBeyondCutoffKeepsItsReadAndBudget()
    {
        var generic = Enumerable.Range(1, 10).Select(i => new KnowledgeHit(
            $"Inventory mobile purchase order overview {i}.", $"https://docs.test/{i}")).ToList();
        var read = new KnowledgeRead(Guid.NewGuid(), null, Guid.NewGuid());
        var workflow = new KnowledgeHit("Receive PO. Choose the actual line and destination. Review and confirm.", "https://docs.test/mobile") { Read = read };
        var selected = KnowledgeExcerpt.SelectEvidence([[.. generic, workflow]], "How do I receive a purchase order in Inventory Mobile?");
        Assert.HasCount(10, selected);
        CollectionAssert.AreEqual(generic.Take(8).ToList(), selected.Take(8).ToList());
        Assert.AreSame(read, selected.Single(x => x.Text.Contains("actual line")).Read);
        Assert.IsTrue(selected.Sum(x => x.Text.Length) <= KnowledgeExcerpt.EvidenceBudget);
    }

    [TestMethod]
    public void LowerRankedRuleCanDisplaceRepetitiveTermsWithoutChangingLeadingResults()
    {
        var hits = Enumerable.Range(1, 12).Select(i =>
            new KnowledgeHit($"Credit credit credit. Account {i}.", $"https://docs.test/{i}")).ToList();
        var rule = new KnowledgeHit("Reverse a posted return before vendor resolution. A credit closes reversal.", "https://docs.test/rule");
        var selected = KnowledgeExcerpt.SelectEvidence([[.. hits, rule]], "Can I reverse a posted return after vendor credit?");
        Assert.Contains(rule, selected);
        Assert.AreEqual(hits[0], selected[0]);
        Assert.HasCount(10, selected);
    }
}
