using Blabbo.Core.Runtime;
using Blabbo.Web.Pages.Agents;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class ReplayEvaluationTests
{
    private static readonly Guid Source = Guid.NewGuid();
    private static ReplayDefinition Test(string expect = "cited") => new("Test", Guid.NewGuid(),
        [new(Guid.NewGuid(), "What is it?", new("grounded", 1000, 400, .0001m, 3, 1, "Knowledge question"))],
        expect, expect == "cited" ? "Check cartons" : null, expect == "cited" ? [Source] : []);
    private static TraceReport Grounded() => new() { Outcome = "grounded", Citations = 1, TotalMs = 1250,
        Calls = [new("Answer", "claude-haiku-5-5", 1000, 50, 0, 0, 0, true, null, null)] };

    [TestMethod]
    public void ThresholdsAndRequiredCitationsUseFinalReply()
    {
        var report = Grounded();
        Assert.AreEqual("Passed", ReplayResult.Evaluate(Test(), [report], "CHECK CARTONS.", [Source]).Status);
        report.TotalMs++;
        report.Calls[0] = report.Calls[0] with { Output = 51 };
        var higher = ReplayResult.Evaluate(Test(), [report], "Check cartons.", [Source]);
        Assert.AreEqual("Review", higher.Status);
        Assert.HasCount(2, higher.Changes);
        var failed = ReplayResult.Evaluate(Test(), [report], "Other answer", [Guid.NewGuid()]);
        Assert.AreEqual("Failed", failed.Status);
        Assert.HasCount(2, failed.Failures);
    }

    [TestMethod]
    public void MissingCostIsUnknownAndOutagesNeverPassAsFallback()
    {
        var report = new TraceReport { Outcome = "no_evidence" };
        var fallback = ReplayResult.Evaluate(Test("abstain"), [report], "", []);
        Assert.IsNull(fallback.Metrics.Single().Cost);
        Assert.AreEqual("Review", fallback.Status);
        report.SearchIssue = "search_timeout";
        Assert.AreEqual("Failed", ReplayResult.Evaluate(Test("abstain"), [report], "", []).Status);
        report.SearchIssue = null;
        report.Outcome = "output_limit";
        Assert.AreEqual("Failed", ReplayResult.Evaluate(Test("abstain"), [report], "", []).Status);
    }
}
