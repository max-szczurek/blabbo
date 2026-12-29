using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Web.Pages.Agents;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class TraceAdviceTests
{
    [TestMethod]
    public void SuccessfulChatAndOrdinaryEditNeedNoWarning()
    {
        Assert.IsEmpty(TraceAdvice.Inspect(new() { Outcome = "answered" }, null));
        var edit = new TraceReport { Outcome = "grounded", Intent = "Edit previous answer", Prior = 2,
            Included = 1, Hits = 18, Selected = 10, EvidenceChars = 900 };
        Assert.IsEmpty(TraceAdvice.Inspect(edit, new() { Budget = 1000, Submitted = true,
            History = [new(null, "Question and answer", "Excluded from edit", false)] }));
        Assert.IsEmpty(TraceAdvice.Inspect(edit, null));
    }

    [TestMethod]
    public void BudgetIsAnObservationAndRequiresAKnownLimit()
    {
        var d = new TraceReport { Outcome = "grounded", EvidenceChars = 17099 };
        var detail = new KnowledgeInspection { Budget = 18000 };
        Assert.IsEmpty(TraceAdvice.Inspect(d, detail));
        d.EvidenceChars = 17100;
        Assert.AreEqual("Evidence budget nearly full", TraceAdvice.Inspect(d, detail).Single().Finding);
        d.EvidenceChars = 18000;
        Assert.AreEqual("Evidence budget full", TraceAdvice.Inspect(d, detail).Single().Finding);
        Assert.IsEmpty(TraceAdvice.Inspect(d, new()));
    }

    [TestMethod]
    public void DistinguishesNewTopicFromMissingHistoryAndRedactsContent()
    {
        var d = new TraceReport { Intent = "New topic", Prior = 0, Outcome = "grounded" };
        Assert.IsEmpty(TraceAdvice.Inspect(d, null));
        d.Prior = 1;
        d.Clipped = 1;
        var checks = TraceAdvice.Inspect(d, new() { Query = "private wording", OutsideWindow = 2,
            History = [new(null, "Question and answer", "Question only (answer withheld)", true)],
            Submitted = true, InvalidCitations = 1 }).ToArray();
        Assert.HasCount(5, checks);
        Assert.IsFalse(checks.Any(c => c.ToString().Contains("private wording")));
        Assert.AreEqual(1, checks.Count(c => c.Finding == "Shortened history"));
        Assert.IsTrue(checks.Any(c => c.Finding == "Unmatched citation references"));
    }

    [TestMethod]
    public void PartialFailureAndRetryOnCitedAnswerUseOnlyDedicatedTime()
    {
        var d = new TraceReport { Outcome = "grounded", SearchIssue = "search_timeout", ToolErrors = 2,
            Stages = [new("Generate cited answer", 7000), new("Retry with focused evidence", 350)],
            Calls = [new("Retry with focused evidence", "Unknown", 0,0,0,0,0,true,"Missing citation",null)] };
        var checks = TraceAdvice.Inspect(d, null).ToList();
        Assert.HasCount(3, checks);
        Assert.AreEqual("Tools", checks.Single(c => c.Finding.Contains("Tool errors")).Destination);
        var retry = checks.Single(c => c.Finding.Contains("retries"));
        StringAssert.Contains(retry.Finding, "350 ms");
        Assert.AreEqual("Knowledge", retry.Destination);
        d.Outcome = "search_timeout";
        d.Stages.Clear();
        checks = TraceAdvice.Inspect(d, null).ToList();
        Assert.HasCount(2, checks);
        Assert.IsFalse(checks.Any(c => c.Finding.Contains(" ms")));
    }

    [TestMethod]
    [DataRow("output_limit", "Model")]
    [DataRow("rate_limited", "Message limits")]
    [DataRow("iteration_limit", "Tools")]
    [DataRow("no_evidence", "Knowledge")]
    [DataRow("uncited", "Knowledge")]
    [DataRow("clarify", "Test knowledge")]
    public void OutcomeOffersRelevantNextStep(string outcome, string target)
    {
        Assert.IsNotNull(TracePanel.Explain(outcome).Advice);
        Assert.AreEqual(target, TraceAdvice.Target(outcome));
    }
}
