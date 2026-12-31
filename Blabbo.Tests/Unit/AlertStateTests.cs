using Blabbo.Core.Data;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class AlertStateTests
{
    private readonly Guid agent=Guid.NewGuid();
    private readonly DateTimeOffset start=new(2026,12,31,1,51,0,TimeSpan.Zero);

    private static ServiceProvider Services()
    {
        var name=Guid.NewGuid().ToString();
        return new ServiceCollection().AddDbContext<BlabboDbContext>(o=>o.UseInMemoryDatabase(name))
            .BuildServiceProvider();
    }

    private static AgentAlerts Worker(ServiceProvider services,int count=5) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["AgentAlerts:RejectionThreshold"]=count.ToString()
        }).Build(), NullLogger<AgentAlerts>.Instance,TimeProvider.System,
            services.GetRequiredService<IServiceScopeFactory>());

    private AgentAlerts.Signal Sample(int minute,string metric="daily-turns",int level=80) =>
        new(agent,metric,level,100,level,start.AddMinutes(minute));

    [TestMethod]
    public async Task RestartCannotRepeatDailyThresholdsAndNewDayResets()
    {
        using var services=Services();
        using var first=Worker(services);
        using var second=Worker(services);
        Assert.AreEqual(1,(await first.Record([Sample(0)],default)).Count);
        Assert.IsEmpty(await second.Record([Sample(61),Sample(122),Sample(183)],default));
        var critical=Sample(244,level:100);
        Assert.AreEqual(critical,(await second.Record([critical],default)).Single());
        Assert.IsEmpty(await first.Record([Sample(245),Sample(305,level:100)],default));
        Assert.AreEqual(1,(await second.Record([Sample(1440)],default)).Count);
        Assert.AreEqual(1,(await second.Record([Sample(1440,"daily-tokens")],default)).Count);
    }

    [TestMethod]
    public async Task OnlyNewRejectionsCanCrossRollingThreshold()
    {
        using var services=Services();
        using var first=Worker(services);
        using var second=Worker(services);
        AgentAlerts.Signal Reject(int minute) => Sample(minute,"rejection-burst",100);
        Assert.IsEmpty(await first.Record([Reject(0),Reject(0),Reject(0)],default));
        Assert.IsEmpty(await second.Record([Reject(61),Reject(63),Reject(62),Reject(64)],default));
        Assert.AreEqual(5L,(await first.Record([Reject(64),Reject(64)],default)).Single().Value);
        Assert.IsEmpty(await first.Record([Reject(64) with { Agent=Guid.NewGuid() }],default));
        Assert.IsEmpty(await first.Record([Reject(69)],default));
        using var custom=Worker(services,2);
        Assert.AreEqual(2L,(await custom.Record([Reject(70)],default)).Single().Capacity);
    }

    [TestMethod]
    public async Task ThrottlingRecoversOnceAfterLastErrorEvenAcrossRestart()
    {
        using var services=Services();
        using var first=Worker(services);
        using var second=Worker(services);
        AgentAlerts.Signal Busy(int minute)=>Sample(minute,"provider-busy",100);
        AgentAlerts.Signal Recovery(int minute)=>Sample(minute,"provider-busy",0);
        Assert.AreEqual(1,(await first.Record([Busy(0),Busy(2),Busy(4)],default)).Count);
        Assert.IsEmpty(await second.Record([Recovery(5),Recovery(8)],default));
        Assert.AreEqual(0,(await second.Record([Recovery(9),Recovery(12)],default)).Single().Level);
        Assert.AreEqual(1,(await first.Record([Busy(14)],default)).Count);
    }
}
