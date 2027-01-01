using Blabbo.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Blabbo.Tests.Infrastructure;

public class AppFactory(string environment, Dictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null, bool runKnowledgeWorker = false) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("BLABBO_SQL_CONNECTION_STRING", TestDb.ConnectionString);
        // Real Key Vault is not needed for these tests; the key ring stays unprotected-at-rest in the shared table
        // only when the setting is absent, so force it empty.
        builder.UseSetting("BLABBO_DATAPROTECTION_KEY_ID", "");
        builder.UseSetting("BLABBO_GOOGLE_CLIENT_ID", "");
        builder.UseSetting("BLABBO_GOOGLE_CLIENT_SECRET", "");
        foreach (var (k, v) in settings ?? [])
            builder.UseSetting(k, v);
        builder.ConfigureServices(services =>
        {
            services.Remove(services.Single(s => s.ServiceType == typeof(IHostedService)
                && s.ImplementationType == typeof(Blabbo.Web.Pages.Agents.SuiteWorker)));
            // Existing sync fixtures drive the manual controls deterministically.
            if (!runKnowledgeWorker)
                services.Remove(services.Single(s => s.ServiceType == typeof(IHostedService)
                    && s.ImplementationType == typeof(KnowledgeSyncWorker)));
            configureServices?.Invoke(services);
        });
    }

    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
}
