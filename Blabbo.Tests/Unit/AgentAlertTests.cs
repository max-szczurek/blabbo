using Blabbo.Core.Services;
using Blabbo.Web.Services;
namespace Blabbo.Tests.Unit;

[TestClass]
public class AgentAlertTests
{
    [TestMethod]
    [DataRow("overloaded_error", true)]
    [DataRow("rate_limit_error", true)]
    [DataRow("authentication_error", false)]
    public void StreamPressureIsClassifiedWithoutReadingErrorMessages(string type, bool busy)
    {
        var stream = new Blabbo.Core.Runtime.StreamingContentAccumulator();
        stream.Apply(new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "error", ["error"] = new System.Text.Json.Nodes.JsonObject { ["type"] = type }
        });
        Assert.AreEqual(busy, stream.Receipt(0, false).Busy);
    }

    [TestMethod]
    public void LegacyPolicyRetainsEnforcementAndAlertBoundaries()
    {
        var policy=AgentLimits.FromJson("{\"turnsPerDay\":100}");
        Assert.IsFalse(policy.HostedDailyMonitorOnly);
        Assert.IsFalse(policy.ManagedDailyMonitorOnly);
        Assert.AreEqual(100, policy.ReservationCap(true));
        Assert.AreEqual(100, (policy with { ManagedDailyMonitorOnly = true }).ReservationCap(false));
        Assert.AreEqual(80, AgentAlerts.Level(81, 100, 80));
        Assert.AreEqual(80, AgentAlerts.Level(99, 100, 80));
        Assert.AreEqual(100, AgentAlerts.Level(100, 100, 80));
        Assert.AreEqual(0,AgentAlerts.Level(79,100,policy.WarnAt));
        Assert.AreEqual(80,AgentAlerts.Level(80,100,policy.WarnAt));
        Assert.AreEqual(100,AgentAlerts.Level(101,100,policy.WarnAt));
        Assert.AreEqual(0,AgentAlerts.Level(999,0,policy.WarnAt));
        Assert.IsNotEmpty((policy with { WarnAt=101 }).Validate());
        var edited=policy with { WarnAt=75, HostedDailyMonitorOnly=true, TokenWarningBudget=999 };
        Assert.IsTrue(AgentLimits.FromJson(edited.ToJson()).HostedDailyMonitorOnly);
    }
}
