using System.Reflection;
using System.Security.Claims;
using Blabbo.Core;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Security;
using Blabbo.Web.Services;
using Blabbo.Web.Widget;
using Azure.Extensions.AspNetCore.DataProtection.Keys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
builder.Services.AddSingleton<OwnerAlertOptions>();
builder.Services.AddScoped<OwnerAlerts>();
builder.Services.AddScoped<OwnerAlertQueue>();
builder.Services.AddScoped<Blabbo.Web.Pages.Agents.SuiteQueue>();
builder.Services.AddScoped<Blabbo.Web.Pages.Agents.SavedReplay>();
builder.Services.AddScoped<Blabbo.Web.Pages.Agents.SavedSuites>();
builder.Services.AddHostedService<Blabbo.Web.Pages.Agents.SuiteWorker>();
builder.Services.AddHostedService<OwnerAlertWorker>();
builder.Services.AddSingleton<AgentAlerts>();
builder.Services.AddSingleton<IAgentSignals>(sp=>sp.GetRequiredService<AgentAlerts>());
builder.Services.AddHostedService(sp=>sp.GetRequiredService<AgentAlerts>());
builder.Services.AddHostedService<DailyAgentMonitor>();
// The framework's request-start event includes query strings, including emailed account tokens.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

var connectionString = config.BlabboValue("BLABBO_SQL_CONNECTION_STRING")
    ?? throw new InvalidOperationException("BLABBO_SQL_CONNECTION_STRING is not configured.");
var csb = new SqlConnectionStringBuilder(connectionString);
if (csb.IntegratedSecurity && !OperatingSystem.IsWindows())
    throw new InvalidOperationException(
        "BLABBO_SQL_CONNECTION_STRING enables Integrated Security (Trusted_Connection=True), which is not supported on this host. Set Trusted_Connection=False.");

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Welcome");
    o.Conventions.AllowAnonymousToPage("/Docs");
    o.Conventions.AllowAnonymousToPage("/Privacy");
    o.Conventions.AllowAnonymousToPage("/Terms");
    o.Conventions.AllowAnonymousToPage("/Account/Login");
    o.Conventions.AllowAnonymousToPage("/Account/Denied");
    o.Conventions.AllowAnonymousToPage("/Account/Email");
    o.Conventions.AllowAnonymousToPage("/Account/Complete");
    o.Conventions.AllowAnonymousToPage("/Error");
    o.Conventions.AllowAnonymousToPage("/Dev/Login");
});
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.AddPolicy(ManagementAuth.NameOfScheme, p => p.AddAuthenticationSchemes(ManagementAuth.NameOfScheme)
        .RequireAuthenticatedUser().RequireClaim("management_account"));
    o.AddPolicy(VisitorAuth.Policy, p => p.AddAuthenticationSchemes(VisitorAuth.Scheme).RequireAuthenticatedUser());
});

builder.Services.AddDbContext<BlabboDbContext>(o => o.UseSqlServer(connectionString));
builder.Services.AddSingleton(sp => new SchemaMigrator(connectionString, sp.GetRequiredService<ILogger<SchemaMigrator>>()));

builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
{
    o.User.RequireUniqueEmail = true;
    o.Password.RequiredLength = 15;
    o.Password.RequireDigit = false;
    o.Password.RequireLowercase = false;
    o.Password.RequireUppercase = false;
    o.Password.RequireNonAlphanumeric = false;
    o.Password.RequiredUniqueChars = 1;
})
    .AddEntityFrameworkStores<BlabboDbContext>()
    .AddDefaultTokenProviders()
    .AddPasswordValidator<BlockedPasswordValidator>();

builder.Services.ConfigureExternalCookie(o => o.ExpireTimeSpan = TimeSpan.FromMinutes(20));
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
{
    o.ValidationInterval = TimeSpan.Zero;
    o.OnRefreshingPrincipal = context =>
    {
        if (context.CurrentPrincipal?.FindFirst(ClaimTypes.AuthenticationMethod) is { } method
            && context.NewPrincipal?.Identity is ClaimsIdentity identity)
            identity.AddClaim(method);
        return Task.CompletedTask;
    };
});
builder.Services.AddHttpClient<IAccountEmail, SendGridAccountEmail>(client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddScoped<AccountLinks>();
builder.Services.AddScoped<AccountCredentials>();
builder.Services.AddSingleton<AccountEmailThrottle>();
builder.Services.AddSingleton<AccountEmailQueue>();
builder.Services.AddHostedService(services => services.GetRequiredService<AccountEmailQueue>());

var auth = builder.Services.AddAuthentication();
auth.AddScheme<AuthenticationSchemeOptions, ManagementAuth>(ManagementAuth.NameOfScheme, null);
builder.Services.AddScoped<Blabbo.Core.Services.ManagementKeys>();
builder.Services.AddScoped<Blabbo.Core.Services.ManagementAgents>();
auth.AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, VisitorTokenHandler>(VisitorAuth.Scheme, null);
var googleId = config.BlabboValue("BLABBO_GOOGLE_CLIENT_ID");
var googleSecret = config.BlabboValue("BLABBO_GOOGLE_CLIENT_SECRET");
if (!string.IsNullOrWhiteSpace(googleId) && !string.IsNullOrWhiteSpace(googleSecret))
    auth.AddGoogle(o =>
    {
        o.ClientId = googleId;
        o.ClientSecret = googleSecret;
        o.Scope.Clear();
        o.Scope.Add("openid");
        o.Scope.Add("email");
        o.SaveTokens = false;
        o.ClaimActions.Remove(ClaimTypes.Name);
        o.ClaimActions.Remove(ClaimTypes.GivenName);
        o.ClaimActions.Remove(ClaimTypes.Surname);
        o.ClaimActions.MapJsonKey(GoogleAccount.VerifiedClaim, "verified_email");
        o.ClaimActions.MapJsonKey(GoogleAccount.VerifiedClaim, "email_verified");
        o.ClaimActions.MapJsonKey(GoogleAccount.HostedDomainClaim, "hd");
        o.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            var url = context.Properties.Items.ContainsKey(GoogleAccount.IntentKey)
                ? QueryHelpers.AddQueryString(context.RedirectUri, "prompt", "select_account")
                : context.RedirectUri;
            context.Response.Redirect(url);
            return Task.CompletedTask;
        };
    });

builder.Services.AddSingleton<Blabbo.Web.Help.HelpSessions>();
builder.Services.AddScoped<Blabbo.Web.Help.AccountHelp>();
builder.Services.AddScoped<Blabbo.Web.Help.PerformanceHelp>();
builder.Services.AddScoped<Blabbo.Web.Pages.Agents.OwnerPerformance>();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Events.OnSigningIn = e =>
    {
        // Security stamp and sliding cookie renewals must not extend key issuance eligibility.
        e.Properties.Items["blabbo.login"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        return Blabbo.Web.Help.HelpSessions.Rotate(e.HttpContext);
    };
    o.Events.OnSigningOut = e => Blabbo.Web.Help.HelpSessions.Rotate(e.HttpContext);
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/Denied";
    o.Cookie.Name = "AgentDock.Auth"; // Preserve existing console sessions on the same host.
});

var vaultCredential = new Lazy<Azure.Core.TokenCredential>(() => CredentialFactory.Create(builder.Environment, config));
builder.Services.AddSingleton(_ => vaultCredential.Value);
builder.Services.AddSingleton(sp => new AttachmentBlobs(
    Uri.TryCreate(config.BlabboValue("Blabbo:Attachments:ContainerUri"), UriKind.Absolute, out var attachmentUri) &&
    attachmentUri.Scheme == "https" && attachmentUri.UserInfo.Length == 0 && attachmentUri.Query.Length == 0
        ? new Azure.Storage.Blobs.BlobContainerClient(attachmentUri, sp.GetRequiredService<Azure.Core.TokenCredential>())
        : null));
builder.Services.AddScoped<ManagedAttachments>();
builder.Services.AddHostedService<Blabbo.Web.Services.AttachmentCleanup>();
builder.Services.AddSingleton<TurnMetricWriter>();
builder.Services.AddSingleton<ITurnMetrics>(sp => sp.GetRequiredService<TurnMetricWriter>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<TurnMetricWriter>());
builder.Services.AddSingleton<VisitorFeedback>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<VisitorFeedback>());
builder.Services.AddSingleton<DiagnosticWriter>();
builder.Services.AddSingleton<ITraceSink>(sp => sp.GetRequiredService<DiagnosticWriter>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<DiagnosticWriter>());
if (!builder.Environment.IsDevelopment() &&
    !string.IsNullOrWhiteSpace(config["WEBSITE_HOSTNAME"]) &&
    !string.IsNullOrWhiteSpace(config.BlabboValue("BLABBO_KEYVAULT_KEY_ID")) &&
    Guid.TryParse(config.BlabboValue("Blabbo:HostedChat:AgentId"), out var hostedAgentId) &&
    hostedAgentId != Guid.Empty)
{
    builder.Services.AddSingleton<HostedAgentWarmup>();
    builder.Services.AddHostedService(services => services.GetRequiredService<HostedAgentWarmup>());
}

// Preserve the existing key ring discriminator and protected payloads.
var dp = builder.Services.AddDataProtection().SetApplicationName("AgentDock").PersistKeysToDbContext<BlabboDbContext>();
var dpKey = config.BlabboValue("BLABBO_DATAPROTECTION_KEY_ID");
if (!string.IsNullOrWhiteSpace(dpKey))
    dp.ProtectKeysWithAzureKeyVault(new Uri(dpKey), vaultCredential.Value);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    var o = new Blabbo.Core.Outbound.OutboundOptions { IsDevelopment = builder.Environment.IsDevelopment() };
    o.AllowHttpForDevelopment = config.BlabboSection("Blabbo:Outbound:AllowHttpForDevelopment").Get<bool>();
    if (config.BlabboSection("Blabbo:Outbound:AllowedPorts").Get<int[]>() is { Length: > 0 } ports)
        o.AllowedPorts = [.. ports];
    o.SelfHosts = [.. (config.BlabboSection("Blabbo:Outbound:SelfHosts").Get<string[]>() ?? [])];
    if (Uri.TryCreate(config.BlabboValue("BLABBO_PUBLIC_BASE_URL"), UriKind.Absolute, out var publicUrl))
        o.SelfHosts.Add(publicUrl.Host);
    if (builder.Configuration["WEBSITE_HOSTNAME"] is { Length: > 0 } self) o.SelfHosts.Add(self);
    return o;
});
builder.Services.AddBlabboCore();
var knowledge = config.GetSection("Blabbo:Knowledge").Get<Blabbo.Core.Knowledge.KnowledgeOptions>() ?? new();
builder.Services.AddSingleton(knowledge);
if (knowledge.UsesAzureFederation && knowledge.Configured)
    builder.Services.AddSingleton<Amazon.Runtime.AWSCredentials>(sp =>
        new Blabbo.Core.Knowledge.AzureBedrockCredentials(sp.GetRequiredService<Azure.Core.TokenCredential>(),
            knowledge.AzureFederationScope, knowledge.WorkloadRoleArn, knowledge.Region));

builder.Services.AddSingleton<Amazon.BedrockAgent.IAmazonBedrockAgent>(sp =>
{
    var aws = new Amazon.BedrockAgent.AmazonBedrockAgentConfig
    {
        RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(sp.GetRequiredService<Blabbo.Core.Knowledge.KnowledgeOptions>().Region), MaxErrorRetry = 1
    };
    var federated = sp.GetService<Amazon.Runtime.AWSCredentials>();
    return federated is null
        ? new Amazon.BedrockAgent.AmazonBedrockAgentClient(aws)
        : new Amazon.BedrockAgent.AmazonBedrockAgentClient(federated, aws);
});
builder.Services.AddSingleton<Amazon.SecurityToken.IAmazonSecurityTokenService>(sp =>
{
    var aws = new Amazon.SecurityToken.AmazonSecurityTokenServiceConfig
    {
        RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(sp.GetRequiredService<Blabbo.Core.Knowledge.KnowledgeOptions>().Region), MaxErrorRetry = 1
    };
    var federated = sp.GetService<Amazon.Runtime.AWSCredentials>();
    return federated is null
        ? new Amazon.SecurityToken.AmazonSecurityTokenServiceClient(aws)
        : new Amazon.SecurityToken.AmazonSecurityTokenServiceClient(federated, aws);
});
builder.Services.AddSingleton<Amazon.S3.IAmazonS3>(sp =>
{
    var options = sp.GetRequiredService<Blabbo.Core.Knowledge.KnowledgeOptions>();
    var config = new Amazon.S3.AmazonS3Config { RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region) };
    var federated = sp.GetService<Amazon.Runtime.AWSCredentials>();
    return federated is null ? new Amazon.S3.AmazonS3Client(config) : new Amazon.S3.AmazonS3Client(federated, config);
});
builder.Services.AddScoped<Blabbo.Core.Knowledge.IKnowledgeDocumentStore>(sp => new Blabbo.Core.Knowledge.S3KnowledgeDocumentStore(
    () => sp.GetRequiredService<Amazon.S3.IAmazonS3>(), sp.GetRequiredService<Blabbo.Core.Knowledge.KnowledgeOptions>()));
builder.Services.AddScoped<Blabbo.Core.Knowledge.IKnowledgeProvider>(sp => new Blabbo.Core.Knowledge.BedrockKnowledge(
    sp.GetRequiredService<Blabbo.Core.Knowledge.KnowledgeOptions>(),
    () => sp.GetRequiredService<Amazon.BedrockAgent.IAmazonBedrockAgent>(),
    () => sp.GetRequiredService<Amazon.SecurityToken.IAmazonSecurityTokenService>()));
builder.Services.AddScoped<Blabbo.Core.Knowledge.KnowledgePublicSources>();
builder.Services.AddScoped<Blabbo.Core.Knowledge.KnowledgeLibraries>();
builder.Services.AddHostedService<Blabbo.Web.Services.KnowledgeSyncWorker>();
builder.Services.AddSingleton<HelpManualWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HelpManualWorker>());
builder.Services.AddScoped<Blabbo.Core.Knowledge.KnowledgeAssignments>();
builder.Services.AddScoped<Blabbo.Core.Knowledge.KnowledgeRetrieval>();
builder.Services.AddScoped<Blabbo.Core.Knowledge.KnowledgeResponseService>();
builder.Services.AddScoped<Blabbo.Core.Knowledge.HostedKnowledgeFacts>();
builder.Services.AddSingleton<IKeyWrapper>(sp =>
{
    var kek = config.BlabboValue("BLABBO_KEYVAULT_KEY_ID");
    if (string.IsNullOrWhiteSpace(kek))
        throw new InvalidOperationException("BLABBO_KEYVAULT_KEY_ID is not configured; secrets cannot be protected.");
    return new KeyVaultKeyWrapper(new Uri(kek), sp.GetRequiredService<Azure.Core.TokenCredential>());
});
builder.Services.AddScoped<ICurrentAccountAccessor, CurrentAccountAccessor>();
builder.Services.AddSingleton<AttemptLimiter>();
builder.Services.AddScoped<AccessGate>();
builder.Services.AddScoped<AccountProvisioner>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddManagementMcp();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<SchemaMigrator>().MigrateAsync();
    var gate = scope.ServiceProvider.GetRequiredService<AccessGate>();
    if (gate.DevLoginEnabled)
        app.Logger.LogWarning("DEV LOGIN IS ENABLED (/dev/login). Remove BLABBO_DEV_LOGIN_SECRET to disable it.");
}

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseHttpsRedirection();
// Serve the current widget at URLs already embedded on beta sites.
app.Use(async (context, next) =>
{
    var original = context.Request.Path;
    if (!original.Equals("/widget/v1/agentdock.js"))
    {
        await next(context);
        return;
    }

    context.Request.Path = "/widget/v1/blabbo.js";
    try { await next(context); }
    finally { context.Request.Path = original; }
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c =>
    {
        if (c.Context.Request.Path.StartsWithSegments("/widget"))
            c.Context.Response.Headers.CacheControl = "public, max-age=300";
    },
});
app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<DevLoginSessionMiddleware>();
// Keep the dashboard and all its POST handlers behind the fallback policy.
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (request.Path == "/" && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.Redirect("/welcome");
            return;
        }
    }
    await next(context);
});
app.UseAuthorization();

app.MapRazorPages();
app.MapWidget();
app.MapManagement();
app.MapManagementMcp();
app.MapHostedChat();
app.MapHostedExecution();
app.MapHostedIntegrations();
app.MapGet("/help/user-manual.md", () =>
    Results.Stream(HelpManualWorker.OpenManual(),
        contentType: "text/plain; charset=utf-8"))
    .AllowAnonymous();

var buildRevision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
app.MapGet("/robots.txt", () => Results.Text("User-agent: *\nAllow: /\nSitemap: https://blabbo.dev/sitemap.xml\n"))
    .AllowAnonymous();
app.MapGet("/sitemap.xml", () =>
{
    var paths = new[] { "/welcome", "/privacy", "/terms" }
        .Concat(Blabbo.Web.Pages.DocsModel.Guides.Select(g => g.Path));
    return Results.Text("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
        string.Concat(paths.Select(p => $"<url><loc>https://blabbo.dev{p}</loc></url>")) + "</urlset>", "application/xml");
}).AllowAnonymous();

app.MapGet("/health", async (HttpContext context, BlabboDbContext db, HelpManualWorker manual, CancellationToken ct) =>
{
    if (context.RequestServices.GetService<HostedAgentWarmup>() is { Finished: false })
        return Results.StatusCode(503);
    return await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ok", revision = buildRevision, helpManual = manual.State, manualSha256 = manual.Digest,
            previousManualVerified = manual.PreviousVerified })
        : Results.StatusCode(503);
})
    .AllowAnonymous();

app.Run();

public partial class Program;
