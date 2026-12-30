using Blabbo.Core.Services;
using Blabbo.Web.Services;
namespace Blabbo.Tests.Unit;

[TestClass]
public class AgentAlertTests
{
    [TestMethod]
    public void LegacyPolicyRetainsEnforcementAndAlertBoundaries()
    {
        var policy=AgentLimits.FromJson("{\"turnsPerDay\":100}");
        Assert.IsFalse(policy.HostedDailyMonitorOnly);
        Assert.AreEqual(0,AgentAlerts.Level(79,100,policy.WarnAt));
        Assert.AreEqual(80,AgentAlerts.Level(80,100,policy.WarnAt));
        Assert.AreEqual(100,AgentAlerts.Level(101,100,policy.WarnAt));
        Assert.AreEqual(0,AgentAlerts.Level(999,0,policy.WarnAt));
        Assert.IsNotEmpty((policy with { WarnAt=101 }).Validate());
        var edited=policy with { WarnAt=75, HostedDailyMonitorOnly=true, TokenWarningBudget=999 };
        Assert.IsTrue(AgentLimits.FromJson(edited.ToJson()).HostedDailyMonitorOnly);
    }
}
