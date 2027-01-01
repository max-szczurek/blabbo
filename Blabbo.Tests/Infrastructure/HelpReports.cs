using Blabbo.Web.Help;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Infrastructure;

internal static class HelpReports
{
    public static async Task<PerformanceHelp.Report> AskAsync(this AppFactory factory, Guid owner, Guid agent, string question)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PerformanceHelp>().ReadAsync(owner, agent,
            PerformanceHelp.Intent(question) ?? throw new AssertFailedException("Unrecognized question"), question, default);
    }
}
