using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Data;

public class BlabboDbContext(DbContextOptions<BlabboDbContext> options)
    : IdentityDbContext<IdentityUser>(options), IDataProtectionKeyContext
{
    public DbSet<SuiteRun> SuiteRuns => Set<SuiteRun>();
    public DbSet<RegressionCase> RegressionCases => Set<RegressionCase>();
    public DbSet<TurnDiagnostic> TurnDiagnostics => Set<TurnDiagnostic>();
    public DbSet<HelpHistoryConsent> HelpHistoryConsents => Set<HelpHistoryConsent>();
    public DbSet<HelpThread> HelpThreads => Set<HelpThread>();
    public DbSet<HelpWorkflow> HelpWorkflows => Set<HelpWorkflow>();
    public DbSet<HelpWorkflowEvent> HelpWorkflowEvents => Set<HelpWorkflowEvent>();
    public DbSet<ManagementKey> ManagementKeys => Set<ManagementKey>();
    public DbSet<ManagementEvent> ManagementEvents => Set<ManagementEvent>();
    public DbSet<AccountLink> AccountLinks => Set<AccountLink>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<KnowledgeLibrary> KnowledgeLibraries => Set<KnowledgeLibrary>();
    public DbSet<KnowledgeLibraryUsage> KnowledgeLibraryUsage => Set<KnowledgeLibraryUsage>();
    public DbSet<KnowledgeSource> KnowledgeSources => Set<KnowledgeSource>();
    public DbSet<AgentKnowledgeLibrary> AgentKnowledgeLibraries => Set<AgentKnowledgeLibrary>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<AgentAllowedOrigin> AgentAllowedOrigins => Set<AgentAllowedOrigin>();
    public DbSet<SkillFile> SkillFiles => Set<SkillFile>();
    public DbSet<AgentSkill> AgentSkills => Set<AgentSkill>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<McpToolSnapshot> McpToolSnapshots => Set<McpToolSnapshot>();
    public DbSet<AgentConnection> AgentConnections => Set<AgentConnection>();
    public DbSet<AgentMcpTool> AgentMcpTools => Set<AgentMcpTool>();
    public DbSet<ToolExecution> ToolExecutions => Set<ToolExecution>();
    public DbSet<HttpTool> HttpTools => Set<HttpTool>();
    public DbSet<AgentHttpTool> AgentHttpTools => Set<AgentHttpTool>();
    public DbSet<HostedIntegration> HostedIntegrations => Set<HostedIntegration>();
    public DbSet<HostedIntegrationKey> HostedIntegrationKeys => Set<HostedIntegrationKey>();
    public DbSet<VisitorSession> VisitorSessions => Set<VisitorSession>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();
    public DbSet<UsageDaily> UsageDailies => Set<UsageDaily>();
    public DbSet<Secret> Secrets => Set<Secret>();
    public DbSet<ProviderCredential> ProviderCredentials => Set<ProviderCredential>();
    public DbSet<ModelCatalogSnapshot> ModelCatalogSnapshots => Set<ModelCatalogSnapshot>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<HelpHistoryConsent>(e =>
        {
            e.ToTable("HelpHistoryConsent");
            e.HasIndex(x => x.AccountId).IsUnique();
            e.HasOne<Account>().WithOne().HasForeignKey<HelpHistoryConsent>(x => x.AccountId);
        });
        builder.Entity<HelpThread>(e =>
        {
            e.ToTable("HelpThread");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<HelpHistoryConsent>().WithMany().HasForeignKey(x => x.ConsentId);
            e.HasOne<Agent>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.NoAction);
        });
        builder.Entity<HelpWorkflow>(e =>
        {
            e.ToTable("HelpWorkflow");
            e.HasIndex(x => new { x.AccountId, x.AgentId }).IsUnique();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Goal).HasMaxLength(200);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<HelpWorkflowStep>(e =>
        {
            e.ToTable("HelpWorkflowStep");
            e.HasKey(x => new { x.WorkflowId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.State).HasMaxLength(16);
        });
        builder.Entity<HelpWorkflowEvent>(e =>
        {
            e.ToTable("HelpWorkflowEvent");
            e.Property(x => x.Action).HasMaxLength(16);
            e.Property(x => x.Kind).HasMaxLength(32);
            e.HasOne<HelpWorkflow>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<IdentityUser>().HasIndex(x => x.NormalizedEmail)
            .HasDatabaseName("EmailIndex").IsUnique().HasFilter("[NormalizedEmail] IS NOT NULL");
        builder.Entity<AccountLink>(e =>
        {
            e.ToTable("AccountLink");
            e.HasKey(x => new { x.Purpose, x.NormalizedEmail });
            e.Property(x => x.Purpose).HasMaxLength(32);
            e.Property(x => x.NormalizedEmail).HasMaxLength(256);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.TokenDigest).HasColumnType("char(64)");
            e.Property(x => x.Binding).HasMaxLength(450);
            e.HasIndex(x => x.TokenDigest).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
        });

        builder.Entity<Account>(e =>
        {
            e.ToTable("Account");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.OwnerUserId).HasMaxLength(450).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
            e.HasIndex(x => x.OwnerUserId).IsUnique();
            e.HasOne<IdentityUser>().WithOne().HasForeignKey<Account>(x => x.OwnerUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Agent>(e =>
        {
            e.ToTable("Agent");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.DefaultModelFamily).HasMaxLength(10);
            e.Property(x => x.PinnedModelId).HasMaxLength(100);
            e.Property(x => x.AllowedModelFamilies).HasMaxLength(30);
            e.Property(x => x.WebSearchDomainMode).HasMaxLength(10);
            e.Property(x => x.IdentityMode).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(10);
            e.Property(x => x.ConcurrencyStamp).IsRowVersion();
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.DeletedUtc).HasColumnType("datetime2(3)");
            e.HasMany(x => x.Origins).WithOne().HasForeignKey(o => o.AgentId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<KnowledgeLibrary>(e =>
        {
            e.ToTable("KnowledgeLibrary");
            e.HasKey(x => new { x.AccountId, x.Id });
            e.Property(x => x.Version).IsRowVersion();
            e.Property(x => x.State).HasMaxLength(16).IsUnicode(false);
            e.Property(x => x.KnowledgeBaseId).HasMaxLength(10).IsUnicode(false);
            e.Property(x => x.UsageDayUtc).HasColumnType("date");
        });
        builder.Entity<KnowledgeLibraryUsage>(e =>
        {
            e.ToTable("KnowledgeLibraryUsage");
            e.HasKey(x => new { x.AccountId, x.LibraryId });
            e.Property(x => x.DayUtc).HasColumnType("date");
            e.HasOne<KnowledgeLibrary>().WithMany().HasForeignKey(x => new { x.AccountId, Id = x.LibraryId }).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeSource>(e =>
        {
            e.ToTable("KnowledgeSource");
            e.HasKey(x => new { x.AccountId, x.LibraryId, x.Id });
            e.HasOne<KnowledgeLibrary>().WithMany(x => x.Sources)
                .HasForeignKey(x => new { x.AccountId, Id = x.LibraryId }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Kind).HasMaxLength(16).IsUnicode(false);
            e.Property(x => x.SeedUrl).HasMaxLength(1024);
            e.Property(x => x.PublicDocumentUrl).HasMaxLength(1024);
            e.Property(x => x.DocumentName).HasMaxLength(200);
            e.Property(x => x.DocumentKey).HasMaxLength(256).IsUnicode(false);
            e.Property(x => x.PreviousDocumentKey).HasMaxLength(256).IsUnicode(false);
            e.Property(x => x.DocumentState).HasMaxLength(16).IsUnicode(false);
            e.Property(x => x.SyncFailure).HasMaxLength(200);
            e.Property(x => x.DataSourceId).HasMaxLength(10).IsUnicode(false);
            e.Property(x => x.IngestionJobId).HasMaxLength(10).IsUnicode(false);
        });
        builder.Entity<AgentKnowledgeLibrary>(e =>
        {
            e.ToTable("AgentKnowledgeLibrary");
            e.HasKey(x => new { x.AccountId, x.AgentId, x.LibraryId });
            e.Property(x => x.VisitorSourcesJson).HasMaxLength(256);
            e.HasOne<KnowledgeLibrary>().WithMany().HasForeignKey(x => new { x.AccountId, Id = x.LibraryId });
            e.HasOne<Agent>().WithMany().HasForeignKey(x => new { x.AccountId, Id = x.AgentId })
                .HasPrincipalKey(a => new { a.AccountId, a.Id }).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<AgentAllowedOrigin>(e =>
        {
            e.ToTable("AgentAllowedOrigin");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Origin).HasMaxLength(300);
        });

        builder.Entity<SkillFile>(e =>
        {
            e.ToTable("SkillFile");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.ContentSha256).HasColumnType("binary(32)");
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.DeletedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<AgentSkill>(e =>
        {
            e.ToTable("AgentSkill");
            e.HasKey(x => new { x.AgentId, x.SkillFileId });
        });

        builder.Entity<Connection>(e =>
        {
            e.ToTable("Connection");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(10);
            e.Property(x => x.BaseUrl).HasMaxLength(2048);
            e.Property(x => x.AuthType).HasMaxLength(20);
            e.Property(x => x.AuthHeaderName).HasMaxLength(100);
            e.Property(x => x.Status).HasMaxLength(10);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.Property(x => x.LastTestedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.DeletedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<McpToolSnapshot>(e =>
        {
            e.ToTable("McpToolSnapshot");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ToolName).HasMaxLength(128);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.SchemaHash).HasColumnType("binary(32)");
            e.Property(x => x.DiscoveredUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<AgentConnection>(e =>
        {
            e.ToTable("AgentConnection");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Alias).HasMaxLength(24);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<AgentMcpTool>(e =>
        {
            e.ToTable("AgentMcpTool");
            e.HasKey(x => new { x.AgentConnectionId, x.ToolName });
            e.HasOne<AgentConnection>().WithMany().HasForeignKey(x => x.AgentConnectionId);
            e.Property(x => x.ToolName).HasMaxLength(128);
            e.Property(x => x.ApprovedSchemaHash).HasColumnType("binary(32)");
        });

        builder.Entity<HttpTool>(e =>
        {
            e.ToTable("HttpTool");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.DeletedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<AgentHttpTool>(e =>
        {
            e.ToTable("AgentHttpTool");
            e.HasKey(x => new { x.AgentId, x.HttpToolId });
        });

        builder.Entity<ToolExecution>(e =>
        {
            e.ToTable("ToolExecution");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ToolUseId).HasMaxLength(100);
            e.Property(x => x.ExposedName).HasMaxLength(128);
            e.Property(x => x.Kind).HasMaxLength(10);
            e.Property(x => x.UpstreamToolName).HasMaxLength(128);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.ErrorCode).HasMaxLength(60);
            e.Property(x => x.ErrorMessage).HasMaxLength(1000);
            e.Property(x => x.ResultPreview).HasMaxLength(4000);
            e.Property(x => x.RequestedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.DecidedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.StartedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.CompletedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.ExpiresUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<HostedIntegration>(e =>
        {
            e.ToTable("HostedIntegration");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.HistoryMode).HasMaxLength(10);
            e.Property(x => x.CredentialMode).HasMaxLength(10);
            e.Property(x => x.WorkspaceArgument).HasMaxLength(128);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.UpdatedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<HostedIntegrationKey>(e =>
        {
            e.ToTable("HostedIntegrationKey");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.KeyHash).HasColumnType("binary(32)");
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.RevokedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<VisitorSession>(e =>
        {
            e.ToTable("VisitorSession");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.TokenHash).HasColumnType("binary(32)");
            e.Property(x => x.IpHash).HasColumnType("binary(32)");
            e.Property(x => x.Mode).HasMaxLength(10);
            e.Property(x => x.ExternalUserId).HasMaxLength(200);
            e.Property(x => x.ExternalDisplayName).HasMaxLength(200);
            e.Property(x => x.HostOrigin).HasMaxLength(300);
            foreach (var p in new[] { nameof(VisitorSession.CreatedUtc), nameof(VisitorSession.LastSeenUtc), nameof(VisitorSession.ExpiresUtc), nameof(VisitorSession.RevokedUtc) })
                e.Property(p).HasColumnType("datetime2(3)");
        });

        builder.Entity<Conversation>(e =>
        {
            e.ToTable("Conversation");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.ExternalUserId).HasMaxLength(200);
            foreach (var p in new[] { nameof(Conversation.CreatedUtc), nameof(Conversation.UpdatedUtc), nameof(Conversation.DeletedUtc), nameof(Conversation.ActiveTurnExpiresUtc) })
                e.Property(p).HasColumnType("datetime2(3)");
        });

        builder.Entity<ChatAttachment>().ToTable("ChatAttachment");
        builder.Entity<ConversationMessage>(e =>
        {
            e.ToTable("ConversationMessage");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Role).HasMaxLength(10);
            e.Property(x => x.ModelId).HasMaxLength(100);
            e.Property(x => x.ModelFamily).HasMaxLength(10);
            e.Property(x => x.StopReason).HasMaxLength(30);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<OwnerAlertPreference>(e =>
        {
            e.ToTable("OwnerAlertPreference");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.Property(x => x.LastTestUtc).IsConcurrencyToken();
        });
        builder.Entity<OwnerAlertDelivery>(e =>
        {
            e.ToTable("OwnerAlertDelivery");
            e.Property(x => x.Stamp).IsRowVersion();
            e.Property(x => x.Status).HasMaxLength(24).IsUnicode(false);
        });

        builder.Entity<AgentIncident>(e =>
        {
            e.ToTable("AgentIncident");
            e.Property(x => x.Resource).HasMaxLength(48);
            e.HasIndex(x => new { x.AccountId, x.AgentId, x.FirstUtc });
            e.HasIndex(x => x.LastUtc);
        });

        builder.Entity<AgentAlertState>(e =>
        {
            e.ToTable("AgentAlertState");
            e.HasKey(x => new { x.AgentId, x.Resource });
            e.Property(x => x.Resource).HasMaxLength(48);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.HasIndex(x => new { x.Resource, x.Level, x.LastUtc });
            e.HasOne<Agent>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UsageDaily>(e =>
        {
            e.ToTable("UsageDaily");
            e.HasKey(x => new { x.AgentId, x.DateUtc });
            e.Property(x => x.DateUtc).HasColumnType("date");
        });

        builder.Entity<Secret>(e =>
        {
            e.ToTable("Secret");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Purpose).HasMaxLength(40);
            e.Property(x => x.Algorithm).HasMaxLength(20);
            e.Property(x => x.Nonce).HasColumnType("binary(12)");
            e.Property(x => x.Tag).HasColumnType("binary(16)");
            e.Property(x => x.WrappedDek).HasMaxLength(512);
            e.Property(x => x.KekId).HasMaxLength(400);
            e.Property(x => x.Hint).HasMaxLength(32);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.ShreddedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<ProviderCredential>(e =>
        {
            e.ToTable("ProviderCredential");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Provider).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.LastErrorCode).HasMaxLength(60);
            e.Property(x => x.CreatedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.LastVerifiedUtc).HasColumnType("datetime2(3)");
            e.Property(x => x.ReplacedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<ModelCatalogSnapshot>(e =>
        {
            e.ToTable("ModelCatalogSnapshot");
            e.HasKey(x => x.ProviderCredentialId);
            e.Property(x => x.ProviderCredentialId).ValueGeneratedNever();
            e.Property(x => x.FetchedUtc).HasColumnType("datetime2(3)");
        });

        builder.Entity<DataProtectionKey>().ToTable("DataProtectionKeys");
    }
}
