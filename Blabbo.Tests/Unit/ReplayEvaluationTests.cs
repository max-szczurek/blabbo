using Blabbo.Core.Runtime;
using Blabbo.Web.Pages.Agents;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class ReplayEvaluationTests
{
    [TestMethod]
    public void EstimatesSeparateSearchesAndRequireMatchingUsage()
    {
        const string model = "claude-haiku-5-5";
        static ReplayMetrics Sample(int input, int output) => ReplayMetrics.From(new TraceReport
        {
            Searches = 3, Calls = [new("answer", model, input, output, 0, 0, 0, true, null, null)]
        });
        var small = Sample(1, 0);
        Assert.AreEqual(.0000001m, small.ModelCost);
        Assert.AreEqual(.0030001m, small.Cost);
        var single = ComparisonPrice.Estimate(model, 1, 2, [small, null], "test turns");
        StringAssert.Contains(single.Summary, "< USD 0.000001");
        StringAssert.Contains(single.Summary, "USD 0.002000");
        StringAssert.Contains(single.Detail, "1 of 2");
        var range = ComparisonPrice.Estimate(model, 3, 2, [Sample(10,0), Sample(20,2), null], "test turns");
        Assert.AreEqual(6, range.Searches);
        Assert.AreEqual(.000003m, range.Low);
        Assert.AreEqual(.000009m, range.High);
        Assert.AreEqual(2, range.Priced);
        StringAssert.Contains(ComparisonPrice.Usage([small], single), "within estimate");
        StringAssert.Contains(ComparisonPrice.Usage([Sample(40, 2)], single), "above estimate");
        Assert.IsNull(ComparisonPrice.Estimate(model, 1, 0, [], "test turns").Low);
        Assert.IsNull(ComparisonPrice.Estimate("other", 1, 1, [small], "test turns").Low);
        Assert.IsNull(ComparisonPrice.Estimate(model, 1, 1, [small with { Pricing = "old" }], "test turns").Low);
        Assert.AreNotEqual(range.Binding, (range with { Model = "other" }).Binding);
        Assert.AreNotEqual(range.Binding, (range with { Turns = 2 }).Binding);
    }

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
