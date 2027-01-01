using System.Net;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Pages.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeGapTests
{
    [TestMethod]
    public void ConservativeGroupingAndOperationalFailures()
    {
        Assert.AreEqual(GapsModel.Normalize("How do I export?"),GapsModel.Normalize(" how  do I EXPORT "));
        Assert.AreNotEqual(GapsModel.Normalize("Enable SSO"),GapsModel.Normalize("Disable SSO"));
        Assert.AreNotEqual(GapsModel.Normalize("What is C#?"),GapsModel.Normalize("What is C++?"));
        foreach (var issue in new[]{"library_limit","deployment_limit","retrieval_failed","search_timeout"})
            Assert.AreNotEqual("No matching evidence",GapsModel.Reason(new() { Outcome="no_evidence",SearchIssue=issue }));
        Assert.IsNull(GapsModel.Reason(new() { Outcome="grounded" }));
        Assert.AreEqual("No usable citation",GapsModel.Reason(new() { Outcome="uncited" }));
        Assert.AreEqual("Clarification needed",GapsModel.Reason(new() { Outcome="clarify" }));
    }

    [TestMethod]
    public async Task OnlyVisibleQuestionsCanBeGroupedReviewedAndReopened()
    {
        TestDb.RequireSql();
        await using var a=await AccountHarness.StartAsync();
        await using var b=await AccountHarness.StartAsync();
        var db=a.Db;
        var agent=new Agent { AccountId=a.AccountId,Name="Gap test" };
        var other=new Agent { AccountId=a.AccountId,Name="Sibling" };
        db.AddRange(agent,other);
        await db.SaveChangesAsync();
        var session=new VisitorSession { AccountId=a.AccountId, AgentId=agent.Id, TokenHash=Guid.NewGuid().ToByteArray(),
            IpHash=new byte[32],HostOrigin="https://example.com",ExpiresUtc=DateTime.UtcNow.AddHours(1) };
        db.Add(session);
        await db.SaveChangesAsync();
        var chat=new Conversation { AccountId=a.AccountId,AgentId=agent.Id,VisitorSessionId=session.Id };
        db.Add(chat);
        await db.SaveChangesAsync();
        int sequence=0;
        TurnDiagnostic Add(string question,string outcome="no_evidence",string mode="Widget",int days=0)
        {
            var turn=Guid.NewGuid();
            db.Add(new ConversationMessage { AccountId=a.AccountId,ConversationId=chat.Id,TurnId=turn,
                DisplayText=question,Sequence=++sequence,ContentJson="[]" });
            var trace=new TurnDiagnostic { Id=Guid.CreateVersion7(), AccountId=a.AccountId,AgentId=agent.Id,
                ConversationId=chat.Id,TurnId=turn,CreatedUtc=DateTime.UtcNow.AddDays(-days),
                Payload=JsonSerializer.Serialize(new TraceReport { Mode=mode,Outcome=outcome }) };
            db.Add(trace);
            return trace;
        }
        Add("Can I export?");
        Add("can I  export",mode:"Blabbo-managed");
        Add("Expired question",days:31);
        var host=Add("Never reveal","uncited","Host-managed");
        host.ConversationId=null;
        host.TurnId=null;
        Add("Service interruption","deployment_limit");
        Add("Already supported","grounded");
        Add("Test only",mode:"Preview");
        await db.SaveChangesAsync();
        var secret=WebHelpers.NewSecret();
        AppFactory Factory(bool group=true)=>new("Staging",new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"]=secret, ["BLABBO_DEV_LOGIN_EMAILS"]=$"{a.Email},{b.Email}",
            ["BLABBO_KEYVAULT_KEY_ID"]="https://unused.invalid/keys/x",
            ["Blabbo:Analytics:GroupQuestions"]=group.ToString()
        },s=>s.AddSingleton(new KnowledgeOptions { AwsAccountId="123456789012",
            ServiceRoleArn="arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn="arn:aws:iam::123456789012:role/retrieve", PilotAccounts=[a.AccountId,b.AccountId] }));
        await using var factory=Factory();
        var client=factory.NewClient();
        var path=$"/Agents/Gaps/{agent.Id}";
        Assert.AreEqual(HttpStatusCode.Redirect,(await client.GetAsync(path)).StatusCode);
        await WebHelpers.LoginAsync(client,a.Email,secret);
        var page=await client.GetStringAsync(path);
        var gaps = await factory.AskAsync(a.AccountId, agent.Id, "Which questions went unanswered?");
        Assert.AreEqual(path + "?tests=false", gaps.Path);
        StringAssert.Contains(gaps.Text, "No matching evidence · 2");
        StringAssert.Contains(gaps.Text, "Host-managed · No usable citation · 1");
        Assert.IsFalse(gaps.Text.Contains("Never reveal") || gaps.Text.Contains("Test only"));
        StringAssert.Contains(page,"2 occurrences");
        StringAssert.Contains(page,"Capacity limit");
        StringAssert.Contains(page,"No usable citation <b>1</b>");
        StringAssert.Contains(page,"Compare &amp; test");
        StringAssert.Contains(page,"Questions to review (1)");
        Assert.IsFalse(page.Contains("Never reveal") || page.Contains("Expired question") ||
            page.Contains("Service interruption") || page.Contains("Test only") || page.Contains("Already supported"));
        StringAssert.Contains(await client.GetStringAsync(path+"?tests=true"),"Test only");
        StringAssert.Contains(await client.GetStringAsync($"/Agents/Gaps/{other.Id}"),"Questions to review (0)");
        Task<HttpResponseMessage> Change(string html,string operation)=>WebHelpers.PostAsync(client,path,
            WebHelpers.Token(html),new() { ["key"]=WebHelpers.FieldValue(html,"key"), ["operation"]=operation });
        var extra=Add("CAN I EXPORT?");
        await db.SaveChangesAsync();
        Assert.AreEqual(HttpStatusCode.Conflict,(await Change(page,"dismiss")).StatusCode);
        foreach (var action in new[]{"review","reopen","dismiss","reopen"})
        {
            page=await client.GetStringAsync(path);
            Assert.AreEqual(HttpStatusCode.Redirect,(await Change(page,action)).StatusCode);
            var after = await factory.AskAsync(a.AccountId, agent.Id, "Which questions went unanswered?");
            StringAssert.Contains(after.Text, action == "reopen" ? "3 open occurrences" : "0 open occurrences, 3 reviewed or dismissed");
            Assert.AreEqual(action == "reopen", after.Text.Contains("No matching evidence · 3"));
            StringAssert.Contains(await client.GetStringAsync(path),action=="reopen" ? "Questions to review (1)" : "Questions to review (0)");
        }
        await using var separate=Factory(false);
        var noGroup=separate.NewClient();
        await WebHelpers.LoginAsync(noGroup,a.Email,secret);
        StringAssert.Contains(await noGroup.GetStringAsync(path),"Questions to review (3)");
        extra.CreatedUtc=DateTime.UtcNow.AddDays(-31);
        await db.SaveChangesAsync();
        StringAssert.Contains(await client.GetStringAsync(path),"2 occurrences");
        chat.DeletedUtc=DateTime.UtcNow;
        await db.SaveChangesAsync();
        StringAssert.Contains(await client.GetStringAsync(path),"Questions to review (0)");
        await WebHelpers.LoginAsync(client,b.Email,secret);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(path)).StatusCode);
    }
}
