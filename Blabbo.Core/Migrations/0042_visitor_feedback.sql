-- Enrollment is independent of publishing a draft. No existing agent is opted in.
CREATE TABLE dbo.FeedbackSetting (
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL PRIMARY KEY,
    Enabled bit NOT NULL,
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
GO
CREATE TABLE dbo.FeedbackResponse (
    Id uniqueidentifier NOT NULL PRIMARY KEY NONCLUSTERED,
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL,
    ConversationId uniqueidentifier NULL,
    Audience binary(32) NOT NULL,
    Surface varchar(12) NOT NULL CHECK (Surface IN ('widget','managed','host')),
    CreatedUtc datetime2 NOT NULL,
    Rating smallint NULL CHECK (Rating IN (-1,1)),
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
CREATE CLUSTERED INDEX IX_FeedbackResponse_Recent ON dbo.FeedbackResponse(AccountId,AgentId,CreatedUtc DESC);
CREATE INDEX IX_FeedbackResponse_Expiry ON dbo.FeedbackResponse(CreatedUtc);
GO
CREATE TABLE dbo.FeedbackComment (
    ResponseId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.FeedbackResponse(Id) ON DELETE CASCADE,
    ProtectedText nvarchar(max) NOT NULL
);
