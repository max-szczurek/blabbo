using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class OwnerAlertTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Mail : IAccountEmail
    {
        public bool Available => true;
        public bool Accept = true;
        public readonly List<string> Sent = [];
        public Task<bool> SendAsync(string to,string subject,string message,string? path,string? action,CancellationToken ct)
        {
            Sent.Add($"{to} {subject} {message} {path}");
            return Task.FromResult(Accept);
        }
    }

    private static async Task<Agent> Seed(AccountHarness a)
    {
        var agent = new Agent { AccountId=a.AccountId, Name="Private agent name" };
        a.Db.Add(agent);
        (await a.Db.Users.SingleAsync(u => u.Email == a.Email)).EmailConfirmed = true;
        await a.Db.SaveChangesAsync();
        return agent;
    }

    [TestMethod]
    public async Task DurableQueueHonorsCooldownRestartEscalationRetryAndConsent()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        var agent = await Seed(a);
        var config = new ConfigurationManager
        {
            ["AgentAlerts:ExpandedAgentIds"]=agent.Id.ToString(), ["AgentAlerts:OwnerEmailEnabled"]="true"
        };
        var options = new OwnerAlertOptions(config);
        var clock = new Clock();
        var mail = new Mail();
        var alerts = new OwnerAlerts(a.Db,options,clock);
        var hash = OwnerAlertOptions.Fingerprint(a.Email);
        var owner = a.AccountId;
        async Task<string> Change(string operation)
        {
            var p = await a.Db.Set<OwnerAlertPreference>().FindAsync(agent.Id);
            return await alerts.Change(owner,agent.Id,operation,p?.Revision ?? Guid.Empty,hash,["daily-turns"],default);
        }
        async Task Tick(int minutes=1)
        {
            clock.Now = clock.Now.AddMinutes(minutes);
            await using var db = new BlabboDbContext(AccountHarness.Options());
            await new OwnerAlertQueue(db,new OwnerAlerts(db,options,clock),options,clock,mail).ProcessAsync(default);
        }
        async Task Incident(int level,string resource="daily-turns")
        {
            clock.Now = clock.Now.AddSeconds(1);
            a.Db.Add(new AgentIncident { AccountId=owner,AgentId=agent.Id,Resource=resource,Level=level,
                FirstUtc=clock.Now.UtcDateTime,LastUtc=clock.Now.UtcDateTime,Peak=level,Capacity=100,Occurrences=1 });
            await a.Db.SaveChangesAsync();
        }

        await Incident(80);
        clock.Now = clock.Now.AddSeconds(1);
        await Change("save");
        await Incident(80,"provider-busy");
        await Incident(80);
        config["AgentAlerts:OwnerEmailEnabled"]="false";
        await Tick();
        Assert.IsEmpty(mail.Sent);
        config["AgentAlerts:OwnerEmailEnabled"]="true";
        await Tick();
        await Tick();
        Assert.HasCount(1,mail.Sent);
        StringAssert.Contains(mail.Sent[0],a.Email);
        StringAssert.Contains(mail.Sent[0],$"/Agents/Analytics/{agent.Id}");
        Assert.IsFalse(mail.Sent[0].Contains(agent.Name));
        await Incident(80);
        await Tick();
        Assert.HasCount(1,mail.Sent);
        mail.Accept=false;
        await Incident(100);
        await Tick();
        await Tick();
        Assert.HasCount(2,mail.Sent);
        await Tick(2);
        await Tick(11);
        await Tick(20);
        Assert.HasCount(4,mail.Sent);
        Assert.IsTrue(await a.Db.Set<OwnerAlertDelivery>().AnyAsync(d=>d.AgentId==agent.Id && d.Status=="Failed" && d.Attempts==3));
        mail.Accept=true;
        await Change("test");
        StringAssert.Contains(await Change("test"),"Wait");
        await Change("mute");
        await Tick(16);
        await Change("resume");
        await Change("test");
        await Change("unsubscribe");
        await Tick(16);
        Assert.HasCount(4,mail.Sent);
        await Change("save");
        await Change("test");
        await Task.WhenAll(Tick(0),Tick(0));
        Assert.HasCount(5,mail.Sent);
        await Tick(16);
        await Change("test");
        var user=await a.Db.Users.SingleAsync(u=>u.Email==a.Email);
        user.Email=TestDb.NewTestEmail();
        await a.Db.SaveChangesAsync();
        await Tick(16);
        user.Email=a.Email;
        await a.Db.SaveChangesAsync();
        await Change("test");
        Assert.IsTrue(await new AgentService(a.Db,clock).DeleteAsync(owner,agent.Id));
        Assert.IsFalse(await a.Db.Set<OwnerAlertPreference>().AnyAsync(p=>p.AgentId==agent.Id));
        Assert.IsFalse(await a.Db.Set<OwnerAlertDelivery>().AnyAsync(d=>d.AgentId==agent.Id));
        await Tick();
        Assert.HasCount(5,mail.Sent);
    }

    [TestMethod]
    public async Task OwnerReviewsVerifiedAddressAndOtherAccountsCannotSubscribe()
    {
        TestDb.RequireSql();
        await using var a=await AccountHarness.StartAsync();
        await using var b=await AccountHarness.StartAsync();
        var agent=await Seed(a);
        var secret=WebHelpers.NewSecret();
        var mail=new Mail();
        await using var factory=new AppFactory("Staging",new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"]=secret, ["BLABBO_DEV_LOGIN_EMAILS"]=$"{a.Email},{b.Email}",
            ["BLABBO_KEYVAULT_KEY_ID"]="https://unused.invalid/keys/x",
            ["AgentAlerts:ExpandedAgentIds"]=agent.Id.ToString(), ["AgentAlerts:OwnerEmailEnabled"]="true"
        },s=>s.AddSingleton<IAccountEmail>(mail));
        var client=factory.NewClient();
        var path=$"/Agents/Alerts/{agent.Id}";
        Assert.AreEqual(HttpStatusCode.Redirect,(await client.GetAsync(path)).StatusCode);
        await WebHelpers.LoginAsync(client,a.Email,secret);
        var page=await client.GetStringAsync(path);
        StringAssert.Contains(page,OwnerAlertOptions.Fingerprint(a.Email));
        var form=new Dictionary<string,string> { ["operation"]="save",["revision"]=Guid.Empty.ToString(),
            ["reviewed"]=OwnerAlertOptions.Fingerprint(a.Email),["resources"]="daily-turns" };
        var result=await WebHelpers.PostAsync(client,path,WebHelpers.Token(page),form);
        Assert.AreEqual(HttpStatusCode.Redirect,result.StatusCode);
        StringAssert.Contains(await client.GetStringAsync(path),"Send test email");
        await WebHelpers.LoginAsync(client,b.Email,secret);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(path)).StatusCode);
        var denied=await WebHelpers.PostAsync(client,path,WebHelpers.Token(await client.GetStringAsync("/")),form);
        Assert.AreEqual(HttpStatusCode.NotFound,denied.StatusCode);
        Assert.IsEmpty(mail.Sent);
    }
}
