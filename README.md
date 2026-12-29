# Blabbo

**Embed a Claude assistant in a website or run it behind your own application API.** Blabbo is a multi-tenant .NET 10 service that manages agent instructions, model access, tool execution, and streaming replies. Each agent runs on its owner's Anthropic account.

[User manual](docs/user-manual.md) · [Run locally](docs/operations.md) · [Integrate your backend](docs/hosted-integrations.md) · [Explore the runtime](Blabbo.Core/Runtime) · [Read the tests](Blabbo.Tests)

## Sharing knowledge with visitors

In **Agents → Edit → Knowledge**, open **+ Add knowledge**. Create or choose a library, add files, text, a document link or a website, and wait for **Ready**. Select the library and check **Allow visitors to use** only for the sources you want this agent to cite. Choose **Save and preview** to test privately in the editor. Publish separately when ready. Publication leaves disabled agents disabled.

- **Early access** (formerly “pilot”) means Knowledge is available to selected accounts.
- **Processing** (“sync” in older guides and API paths) prepares a document for search. Ready documents start private.
- **Visitor approval** (called a “grant” in older technical notes) covers one source version for one agent. Replacing a file or text, refreshing a link or recrawling a website requires fresh approval and publication for that source. Other sources keep their approvals.
- **Withdraw visitor access everywhere** immediately revokes that source’s approvals across agents. To remove it from just one agent, clear its checkbox and publish that draft.

Before removing one source or deleting a whole library, review the affected agents in **Knowledge**. The list includes published assignments even when a draft has detached the library.

The editor, [API](docs/management.md#change-one-source-approval), [MCP](docs/management-mcp.md#change-one-source-approval) and Blabbo Help use the same draft approvals. Check **Draft** for saved changes and **Visitors** for what the published agent can use now. A private draft selection can still be live until you publish the removal.

## How Blabbo answers a question about the current page

Inventory is a private web application for tracking warehouse stock and purchase orders. It uses Blabbo behind its own chat interface. A buyer looking at a purchase order can ask a question without copying the order number into chat.

> How many units are still outstanding on this order?

The browser sends the question and a small snapshot of the selected order to Inventory’s API. The backend supplies the conversation history and a short-lived credential for the buyer’s active organization. Blabbo can then look up current quantities through the Model Context Protocol (MCP) and stream the answer back.

**Inventory** authenticates the buyer and checks their organization membership. **Blabbo** decides which tools Claude can see on this turn. **The MCP server** authorizes each operation against the delegated credential. The order number tells Claude what “this order” means. It grants no access.

```mermaid
sequenceDiagram
    participant B as Browser
    participant H as Inventory API
    participant A as Blabbo
    participant C as Claude
    participant M as Inventory MCP
    B->>H: Question and selected order
    H->>H: Verify membership and load history
    H->>A: Integration key, user, workspace, messages, context and delegated token
    A->>C: Instructions, messages, snapshot and read-only tool schemas
    C-->>A: Request a lookup
    A->>M: Bind organization and present delegated token
    M-->>A: Authorized order quantities
    A->>C: Tool result
    loop Reply stream
        C-->>A: Text
        A-->>H: Server-sent event
        H-->>B: Reply fragment
    end
    H->>H: Save completed reply
```

## Choose an integration

| If you need… | Start with | Conversation history |
| --- | --- | --- |
| A public assistant on an allowed website | [Embedded widget](#embed-the-widget) | Blabbo, scoped to a visitor session |
| A custom chat UI with signed-in users | [Hosted API with managed history](docs/hosted-integrations.md#blabbo-stores-history) | Blabbo, scoped to integration, user, and workspace |
| Chat inside an application with its own retention and access rules | [Hosted API with host history](docs/hosted-integrations.md#host-application-stores-history) | Your application supplies the relevant messages on each turn |

All three paths use the same agent editor. Set instructions, attach reusable Markdown skills, select models available to your account, and configure usage limits. Test the agent in **Preview** before enabling it.

### Embed the widget

For a public agent, add the exact origin of the host page, and copy the script from **Embed**. Replace the example values below with your deployment and agent ID.

```html
<script src="https://agents.example.com/widget/v1/blabbo.js"
        data-agent-id="c922eb28-c6db-49eb-8be8-1989dcfa5a40" async></script>
```

The default launcher opens a docked panel. Add `data-mode="fullscreen"` for a dedicated chat page. Both layouts render Markdown, keep the composer visible, and support chat history. Widget agents can use cited web search, MCP connections, and custom HTTP tools with approval prompts.

If you enable `data-session-id`, generate a random GUID per conversation scope and treat it as a bearer secret. Anyone with the same ID can reopen that chat. Omit it for browser-managed sessions.

The loader opens an iframe with a per-agent `frame-ancestors` policy. Allowed origins control where the frame can appear. Anyone who can use the public widget can ask it to use its configured tools. Keep private account data behind an authenticated integration.

### Connect your backend

Create a **Hosted integration**, choose the history owner, and store its server key in your backend. Start with a read-only tool such as `get_order`. When you configure a workspace argument, Blabbo removes that field from the model's tool schema and injects the trusted value at execution time.

Hosted writes require an explicit `write:tool_name` entry. That entry authorizes execution **without a widget confirmation prompt**. A turn with page context or attachments restricts hosted MCP access to read-only tools, even when writes are enabled.

### Choose MCP tools for each screen

A single hosted agent can serve several screens in the same conversation. For example, an order details page can offer order and receipt lookups. When the user moves to stock, the backend can send a different list with the next message.

```json
{
  "messages": [{ "role": "user", "text": "Has order PO-1042 arrived?" }],
  "allowedMcpTools": ["get_order", "get_receipt"]
}
```

Use the exact tool names from the MCP server. Blabbo shows the model only tools allowed by both the integration and the current turn, and checks each call against that same list. Send `[]` to disable MCP for a turn. Omitting the field or sending `null` uses the integration defaults.

Compute the list on the host server. A browser can report which screen is open, so keep user, workspace, record and write authorization in your application and MCP service. When retrying a message, preserve its restrictions and check current permissions again.

Both history modes support this field. See the [hosted request examples and authorization rules](docs/hosted-integrations.md#limit-tools-for-one-turn) for details, including multipart file requests.

### Ask questions about files

Enable **Chat attachments** per agent. A host can further restrict uploads for a particular page when overrides are enabled. Answers can cite a PDF page, spreadsheet range, or image. The widget renders clickable references. Custom clients [resolve references against authorized files](docs/hosted-integrations.md#chat-attachments).

| Input | How Blabbo uses it |
| --- | --- |
| PDF, JPEG, PNG, WebP, GIF | Supplies document or image content to Claude |
| Markdown, plain text, DOCX | Extracts text for the assistant to read and search |
| CSV, XLSX | Supports row selection and aggregation. Excel formulas use cached values |

The history owner stores the originals and handles scanning. Blabbo-managed files require [private Blob Storage and malware scanning](docs/operations.md#managed-attachments). A host that owns history forwards only the authorized files needed for a turn. Claude receives the selected content, and answers may quote it even after the original expires.

## Engineering notes

- **Bounded execution.** [Host-managed turns](Blabbo.Core/Runtime/HostedExecutionService.cs) allow up to ten tool calls. Independent reads can run four at a time. If a batch includes a write, the runtime executes that batch in order. A lost reply can still follow a successful write. Check the resulting state before retrying.
- **Credential isolation.** [Envelope encryption](Blabbo.Core/Security/SecretCrypto.cs) uses a separate AES-256-GCM key per stored secret. Azure Key Vault wraps each key. Authenticated data binds the ciphertext to its account, secret ID, and purpose.
- **Outbound requests.** MCP and HTTP connections use a [shared HTTP client policy](Blabbo.Core/Outbound) that checks destinations and blocks private and self-referencing addresses.
- **Schema changes.** [Embedded SQL migrations](Blabbo.Core/Migrations) run at startup under a [SQL application lock](Blabbo.Core/Data/SchemaMigrator.cs) so concurrent workers serialize upgrades.

## Develop and operate

Manage agents with the [HTTP API](docs/management.md) or [connect an MCP client](docs/management-mcp.md).

With the .NET 10 SDK, run these commands from the repository root.

```bash
dotnet build Blabbo.slnx
dotnet test Blabbo.Tests
```

SQL-backed tests skip without a configured database. Running the full application also requires SQL Server or Azure SQL and access to a Key Vault key. The [operations guide](docs/operations.md) covers local sign-in, test prerequisites, configuration, and Azure deployment.

| Where to start reading | What to look for |
| --- | --- |
| [Blabbo.Web](Blabbo.Web) | Razor Pages editor, [API endpoints](Blabbo.Web/Widget), and [browser widget](Blabbo.Web/wwwroot/widget/v1) |
| [Blabbo.Core](Blabbo.Core) | [Managed conversations](Blabbo.Core/Runtime/ChatTurnService.cs), [workspace binding](Blabbo.Core/Mcp/HostedMcpTurn.cs), and [attachment policy](Blabbo.Core/Runtime/AttachmentPolicy.cs) |
| [Blabbo.Tests](Blabbo.Tests) | [History isolation](Blabbo.Tests/Integration/HostedIntegrationTests.cs), [tool approvals](Blabbo.Tests/Integration/McpApprovalTests.cs), and [file handling](Blabbo.Tests/Unit/AttachmentTests.cs) |

## License

Copyright 2026 Max Szczurek. Licensed under the [GNU Affero General Public License, version 3 only](LICENSE) (`AGPL-3.0-only`).

The browser widget bundles [marked](Blabbo.Web/wwwroot/widget/v1/vendor/marked.LICENSE.md) and [DOMPurify](Blabbo.Web/wwwroot/widget/v1/vendor/dompurify.LICENSE), which keep their own licenses.
