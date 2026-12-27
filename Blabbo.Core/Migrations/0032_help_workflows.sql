CREATE TABLE dbo.HelpWorkflow (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    AgentId uniqueidentifier NOT NULL,
    Version uniqueidentifier NOT NULL,
    Goal nvarchar(200) NOT NULL,
    UpdatedUtc datetime2 NOT NULL,
    CONSTRAINT UQ_HelpWorkflow_Target UNIQUE (AccountId, AgentId)
);
CREATE TABLE dbo.HelpWorkflowStep (
    WorkflowId uniqueidentifier NOT NULL REFERENCES dbo.HelpWorkflow(Id) ON DELETE CASCADE,
    Kind nvarchar(32) NOT NULL,
    Position int NOT NULL,
    State nvarchar(16) NOT NULL,
    PRIMARY KEY (WorkflowId, Kind)
);
CREATE TABLE dbo.HelpWorkflowEvent (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    WorkflowId uniqueidentifier NOT NULL REFERENCES dbo.HelpWorkflow(Id) ON DELETE CASCADE,
    Action nvarchar(16) NOT NULL,
    Kind nvarchar(32) NULL,
    CreatedUtc datetime2 NOT NULL
);
CREATE INDEX IX_HelpWorkflowEvent_Plan ON dbo.HelpWorkflowEvent(WorkflowId, CreatedUtc);
