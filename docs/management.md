# Blabbo management API

Create a personal key in **Settings → Personal API keys**. Give each application its own expiring key. Grant access only to trusted servers. Keys cover the entire management API, including publishing and deletion. Personal keys also grant transcript access, hosted key issuance and provider replacement. Provider keys are write-only. Login methods and personal key administration remain in the console. For key rotation and emergency revocation, see the [user manual](user-manual.md#manage-personal-api-keys).

## First request

Inject BLABBO_MANAGEMENT_KEY from a secret manager into the process environment. This example uses Python's standard library. It prints only agent names. Do not log headers or key creation responses.

```python
import json
import os
from urllib.request import Request, urlopen

request = Request("https://blabbo.dev/api/v1/agents?page=1&size=50",
                  headers={"Authorization": "Bearer " + os.environ["BLABBO_MANAGEMENT_KEY"]})
with urlopen(request, timeout=15) as response:
    page = json.load(response)
    print(page["total"], [agent["name"] for agent in page["items"]])
```

The [OpenAPI document](management.openapi.json) covers the current endpoints. All require HTTPS. The server checks key validity on every call. A successful check updates last use, including **Test key**. Invalid, expired, suspended and revoked access returns 401. Foreign and missing agents both return 404. The current single-instance limit is 120 requests per IP per minute. On 429, wait a minute before retrying. Keep X-Request-Id for troubleshooting.

| GET path under /api/v1 | Result |
| --- | --- |
| /auth/check | 204 with no body |
| /agents | Root agent names, IDs, published and enabled flags. Page starts at 1, size defaults to 50 and is capped at 100. |
| /agents/{id} | Draft and published snapshots, either of which may be null. Effective means the editor version, preferring the draft. Visitors use the published version when enabled. |
| /agents/{id}/changes | Field names that differ in the selected view below. A first draft returns unpublished. |
| /agents/{id}/preview | Effective settings and an owner-only preview link. Sign into Blabbo to run the preview. |
| /agents/{id}/embed | Published origins, enabled state, embed page link and loader snippet for public agents. |

The detail and changes views include model, appearance, origins, limits, attachment policy, session IDs and web search. The changes view reports instruction changes as `systemPrompt` without returning the text. Binding and knowledge approval differences are outside this view. Review the entire draft in the editor before publishing someone else's changes. Use a root ID for every lookup.

## Change an agent

Every write requires a fresh UUID in `Idempotency-Key`. Reuse that UUID with the **same key, operation, target, If-Match and exact body bytes** after a lost response. Blabbo replays the original successful status, ID and revision with `Idempotency-Replayed: true`. A changed request with that UUID returns 409. After replay, read the resource again for its current state.

For existing agents, send the **quoted ETag** from GET /agents/{id} or the preceding write in `If-Match`. This checks both the draft and published versions. A missing precondition returns 428. On 412, reload and review the latest changes before submitting a new operation. A successful create or duplicate returns 201 with the root ID and Location. Other writes return 200 with the root ID, except deletion which returns 204. All successful writes except deletion return a new or current ETag.

| Method and path under /api/v1 | Effect |
| --- | --- |
| POST /agents | Create an unpublished, disabled agent. Supply a JSON object with at least a name. |
| PATCH /agents/{id}/draft | Save partial JSON settings to the private draft. The first edit of a published agent forks its saved settings and assignments. |
| POST /agents/{id}/publish | Publish the entire draft, including existing assignments, after validation. A live agent starts using the changes. A disabled agent stays disabled. |
| POST /agents/{id}/discard | Remove a pending draft of a published agent. To remove a never-published agent use DELETE. |
| POST /agents/{id}/duplicate | Make a disabled copy from the root settings using the dashboard's duplicate operation. Pending edits to a published agent are excluded. |
| POST /agents/{id}/enable or /disable | Turn visitor access on or off. Publication is required to enable. |
| DELETE /agents/{id} | Remove the agent and its draft and revoke their visitor sessions. |

Only create and patch take a body. Send application/json up to 256 KiB. Omitted fields are preserved, nested objects merge, arrays replace, and an empty array clears a list where allowed. Clear `description` and `pinnedModelId` with null. Clear `systemPrompt`, `appearance.welcomeMessage` and `appearance.placeholder` with an empty string. Instructions are write-only. Unknown fields, duplicate names, wrong types or empty patches return 400. Invalid combinations return 422 with details. Never send the whole read response as a patch. For knowledge use the separate endpoint below. Use /agents/{id}/bindings for skills and tools.

Use the [OpenAPI schemas](management.openapi.json) for exact field names. Model families are haiku, sonnet and opus. Include the default family in allowedModelFamilies. Locking a family requires clearing pinnedModelId and disabling showModelSelector.

### Example with an explicit publication checkpoint

Set BLABBO_AGENT_ID to a disposable root agent. This example stops before changing an existing pending draft. Review the settings in Blabbo after the patch. Publication applies to every visitor of an enabled agent.

```python
import json, os, uuid
from urllib.request import Request, urlopen

url = "https://blabbo.dev/api/v1/agents/" + str(uuid.UUID(os.environ["BLABBO_AGENT_ID"]))
headers = {"Authorization": "Bearer " + os.environ["BLABBO_MANAGEMENT_KEY"]}

def call(method, suffix="", version=None, body=None):
    h = headers.copy()
    if version:
        h.update({"If-Match": version, "Idempotency-Key": str(uuid.uuid4())})
    data = None
    if body is not None:
        h["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    with urlopen(Request(url + suffix, data=data, headers=h, method=method), timeout=30) as response:
        return json.load(response), response.headers["ETag"]

agent, version = call("GET")
if agent["draft"] and agent["published"]:
    raise SystemExit("Review the pending draft before making changes.")
_, saved = call("PATCH", "/draft", version, {"appearance": {"title": "Product support"}})
review, current = call("GET")
if current != saved or review["draft"]["appearance"]["title"] != "Product support":
    raise SystemExit("Draft changed. Review again.")
if input("Publish the entire reviewed draft? Type publish to continue. ") == "publish":
    call("POST", "/publish", saved)
    print(call("GET")[0]["published"]["appearance"]["title"])
```

To try the flow without changing an existing agent, open **Test draft publishing** in the one-time personal key dialog. Keep the page open until it confirms removal of the temporary disabled agent.

## Manage skills and tools

Shared resource edits take effect for all agents using them. To stage a change, create a separate resource and switch the assignment in the draft. Deletion returns 409 while a dependency is in use. Remove assignments and publish first.

Every write requires a new UUID in Idempotency-Key. For writes to an existing resource, send its latest individual GET ETag in If-Match. Reload after changing it. Creation returns 201 with an id, update returns 200 and deletion returns 204. The request limit is 512 KiB for resources and 256 KiB for bindings.

| Path under /api/v1 | Methods and behavior |
| --- | --- |
| /skills | GET list, POST one UTF-8 Markdown file as multipart field file or JSON with fileName and content. Limit 64 KiB. Duplicate filenames return 409. |
| /skills/{id} | GET content and rendered previewHtml, PATCH with content, DELETE |
| /connections | GET list, POST with name, kind (Http or Mcp), baseUrl, authType (None or Bearer), optional bearerToken, staticHeaders and timeoutSeconds (default 30) |
| /connections/{id} | GET settings, header names and discovered tools, PUT configuration, DELETE |
| /connections/{id}/test | POST without a body. Check ok and toolCount. |
| /connections/{id}/discover | POST without a body to refresh MCP tools. GET the connection to review toolName, inputSchema, schemaHash and defaultConfirm. |
| /http-tools | GET list, POST an HTTP tool definition like the one below |
| /http-tools/{id} | GET definition and version, PUT full definition, DELETE |
| /http-tools/{id}/test | POST sample JSON arguments, even {} for no parameters. Inspect ran, isError, status, httpStatus and durationMs. |
| /http-tools/{id}/usage | GET started and succeeded counts across retained agent executions. Direct tests are excluded. |
| /agents/{id}/bindings | GET effective and published assignments or PUT the complete draft selection |

Connection kinds are fixed. Use a base URL without a query or fragment. Put secrets only in bearerToken. Omitting the token or staticHeaders preserves them at the same URL with unchanged authentication. Changing the URL drops omitted headers and requires a fresh token for Bearer. To remove credentials choose None and supply empty headers.

**Tests make real requests** and may modify remote data. Review the target and arguments first. Blabbo reserves each test or discovery request before calling the service. Reusing the same UUID returns 409 without repeating the call. If the result was lost, check the remote service before trying again. Raw test output and credential values are excluded from responses.

### Example HTTP tool and assignment

Create an Http connection to a service you control. Replace the example ID with the returned connection ID and POST to /http-tools.

~~~json
{
  "name": "inventory_status",
  "displayName": "Inventory status",
  "description": "Read current warehouse availability.",
  "connectionId": "11111111-1111-4111-8111-111111111111",
  "inputSchema": {"type":"object","properties":{},"additionalProperties":false},
  "execution": {"method":"GET","urlTemplate":"/availability","response":{"select":["available"]}}
}
~~~

GET /agents/{id}/bindings. Start with effective and preserve every assignment you want to keep. Replace the sample skill and HTTP tool IDs with your own. PUT the selection using the agent ETag.

~~~json
{
  "skills": ["22222222-2222-4222-8222-222222222222"],
  "mcp": [],
  "httpTools": [{"httpToolId":"33333333-3333-4333-8333-333333333333","enabled":true,"requiresConfirmation":false}]
}
~~~

Skill order follows the array. Each MCP entry requires connectionId, alias, enabled and tools. Each tool requires toolName, requiresConfirmation and the exact schemaHash from discovery. Review changed schemas before granting access again. Use confirmation for consequential operations.

All three arrays are required. Empty arrays clear their assignments. Review the full draft and POST /agents/{id}/publish with the new agent ETag and a fresh UUID. To withdraw only the HTTP tool above, keep skills and mcp, set httpTools to [], save and publish again.

## Manage knowledge

Knowledge routes require early access. All paths below are relative to /api/v1. Send a new UUID in Idempotency-Key for each mutation. For an existing library or any source mutation include If-Match with the quoted library ETag from GET /libraries/{libraryId}. Use the agent ETag for assignment and publication. Reload on 412. Retry a lost response with identical headers and bytes, including any multipart boundary. Library receipts (201 for creation, 202 for other changes) contain the library id and status URL. Read that URL to verify completion or inspect failure before starting another operation.

| Request | Use |
| --- | --- |
| GET or POST /libraries | List your libraries or create one with {"name":"Product"}. Include url, permission, depth and crawlHost for a website. |
| GET, PATCH or DELETE /libraries/{libraryId} | Inspect state, jobId, etag and sources, rename with {"name":"New name"}, or start removal. During deletion use POST /progress on this library until GET returns 404. |
| POST /libraries/{libraryId}/sources | Add a source using a format below. Read the library to find its new source ID. |
| GET, PUT or DELETE /libraries/{libraryId}/sources/{sourceId} | Inspect, replace a document, refresh a link, or remove the source. Document removal continues in the background. Poll until the source disappears. |
| PUT /libraries/{libraryId}/sources/{sourceId}/visibility | Deprecated. Retained for v1 compatibility. True never approves a source. False immediately withdraws that source across all agents. |
| POST /libraries/{libraryId}/sync or /libraries/{libraryId}/sources/{sourceId}/sync | Start or retry indexing. Poll the library for Ready and verify indexed on the source. File uploads queue automatically. |
| POST /libraries/{libraryId}/search | Send {"agentId":"…","query":"…"} for owner retrieval with an assigned agent. No write headers needed. This consumes retrieval quota and may include private text. |
| GET or PUT /agents/{id}/knowledge | Read effective and published selections, or replace the complete draft selection. |
| PATCH /agents/{id}/knowledge | Change one assigned source approval in the draft. |

Set permission to true only when authorized to index the content. Send multipart/form-data with one file field named file (up to 10 MiB) and permission=true, or JSON like one of these examples.

~~~json
{"kind":"text","title":"Hours","text":"Open weekdays.","permission":true}
~~~
~~~json
{"kind":"link","url":"https://example.org/guide.pdf","permission":true}
~~~
~~~json
{"kind":"website","url":"https://example.org/docs/","depth":1,"crawlHost":false,"permission":true}
~~~

Omit url when refreshing an existing link by PUT. Add websites with POST and recrawl with sync. Keep crawlHost false for path scope. Additions and removals preserve sibling approvals. Replacing text or a file, refreshing a link or recrawling a website retires only the affected approval across agents. Prefer a targeted source sync. Full sync can pause retrieval and resets approval for each website it recrawls. Recheck visitorApprovalNeedsReview and visitorSourcesNeedingReview after edits.

### Change one source approval

1. GET /agents/{id}/knowledge. Read the agent ETag and the source in `sources` by library and source ID. This list covers both draft and published assignments. Check `status.processing`, `status.draftApproval`, `status.canApprove`, `status.visitorAccess` and `status.pendingRemoval`. Live describes published knowledge on an enabled agent. Channel restrictions still apply.
2. For an assigned source, PATCH the same URL with Content-Type application/json, If-Match set to that quoted agent ETag and a new Idempotency-Key UUID. Use the reviewed sourceId and sourceVersion. For example

~~~json
{"sourceId":"22222222-2222-4222-8222-222222222222","sourceVersion":2,"approved":true}
~~~

3. Read again. First approval may rotate the version. False removes only this exact draft approval. Other sources, assignments and the required setting stay intact. On 412 or 422, reload and review before changing anything. Resolve stale approvals in the editor or with a reviewed full PUT. Publishing is separate.

The legacy /visibility write and visitorEligible field are deprecated for the remainder of v1. Never use that field to infer visitor access. True cannot approve or publish. False immediately withdraws the source across agents. Reopening never restores prior approvals.

### Publish one reviewed source

1. Wait for processing to finish and GET the library. Skip the legacy visibility endpoint. Review its content and copy its current approvalVersion. Never automatically approve a new version after a conflict.
2. GET /agents/{id}/knowledge. Preserve any other desired entries. PUT the complete selection using that ETag. This example assigns one library and approves only one revision, even if other sources are ready. Read back the effective selection after saving. First approval can rotate the source version and library ETag.

~~~json
{"libraries":["11111111-1111-4111-8111-111111111111"],"required":true,"visitorSources":[{"sourceId":"22222222-2222-4222-8222-222222222222","sourceVersion":2}]}
~~~

3. Compare effective and published. Review the entire draft, then POST /agents/{id}/publish with the latest agent ETag and a fresh UUID. Check published and test as a visitor. An empty visitorSources array grants no sources. Replacements require fresh review, approval and publication.

## Manage hosted integrations

Use a personal management key on /api/v1. Give the hosted application backend only the integration key issued in step 3. Treat the issuance response as a secret. Never log it. All writes require a fresh UUID in Idempotency-Key. Each write to an existing integration, including a key change, requires the latest quoted integration ETag in If-Match. Read the integration again after every change. On 412, review the current settings and keys before retrying.

1. Publish and enable the target agent. POST /hosted-integrations with the agent root ID. The 201 response contains the new integration id.

~~~json
{"name":"Support backend","agentId":"11111111-1111-4111-8111-111111111111","historyMode":"Host","enabled":true}
~~~

2. GET /hosted-integrations/{id} to read the settings, key metadata and ETag. GET /hosted-integrations lists integrations. Host means your backend sends conversation history. Blabbo means Blabbo stores it. The agent and history mode are immutable.
3. POST /hosted-integrations/{id}/keys with {"name":"Production backend"}. Save the returned id and secret in a trusted server secret store. Only the first 201 response includes the secret. Replaying identical bytes with the original headers returns 200 with id and secretUnavailable. If the secret was lost, revoke that ID and issue another. GET /hosted-integrations/{id}/keys returns metadata only.
4. Check the key with GET /api/hosted-integrations/v1/{id}/attachment-policy. Supply Authorization with Bearer and the hosted secret, plus X-Blabbo-User and X-Blabbo-Workspace using UUIDs verified by your backend. See [hosted requests and streaming](hosted-integrations.md).
5. For rotation, issue a second key, switch your service and verify it. Read the latest ETag and DELETE /hosted-integrations/{id}/keys/{keyId} to revoke the first key. Expect 204. The old key returns 401 on subsequent requests. Revoking a personal management key does not revoke hosted credentials it issued.
6. PUT /hosted-integrations/{id} replaces the full configuration. Include name, agentId, historyMode and enabled. Optional fields are connectionId, credentialMode (Stored or PerTurn, required for MCP), workspaceArgument, allowedTools (array of exact tool names) and pageContextEnabled. Omission clears optional settings. A write: prefix grants standing approval for that tool. Review these grants before saving. Setting enabled to false suspends access for every key. Revoke the keys to prevent reuse on reactivation.
7. DELETE /hosted-integrations/{id} removes a disabled integration only after all keys are revoked and there are no stored sessions or conversations. A 409 leaves it intact. Disable integrations with retained history.

## Account operations

These routes also require a personal management key. For each mutation use Idempotency-Key and the ETag of the indicated resource. Replaying a search or refresh returns 409 to avoid repeating outbound work.

| Route | Purpose |
| --- | --- |
| GET /provider | Anthropic configuration status, cached models and credential revision. No key or hint. |
| PUT /provider | Send apiKey in a JSON body with the provider ETag. Replaces the account-wide credential used by all agents. GET again to check verification status. |
| DELETE /provider | Remove the credential using the provider ETag. This interrupts model access for all agents on the account. |
| POST /provider/refresh | Refresh the model catalog using the provider ETag. Check available and fromSnapshot. |
| POST /agents/{id}/test-search | Use the agent ETag to run the account’s billable web search check without changing agent settings. |
| GET /agents/{id}/transcripts | List retained conversations, including previews. |
| GET /agents/{id}/transcripts/{conversationId} | Read displayed user and assistant text. Raw tool inputs, results and session identifiers are excluded. Treat message text as private. |

Transcript pages accept page (starting at 1) and size (1–100, default 50) and return total and items.

## Operation inventory

The routes documented above are available now. Other routes below are proposed. For current tool names and availability, use the [management MCP server](management-mcp.md) and tools/list. The inventory below includes proposed names. Signed-in [Help](blabbo-help.md) supports selected agent settings and reviewed draft edits through a separate cookie-bound path. Review means explicit approval before any write. UI only means no external management operation. The server resolves the actor and account on each request.

| Screen | Handler or client action | Core method or service | Validation | Affects | REST under /api/v1 | MCP proposal | Help | Regression coverage or next test |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Agents | Get, View | AgentService.ListAsync, account preference | owner | roots, view | GET /agents, view UI only | list_agents | read | ManagementTests |
| Agents | Duplicate, Toggle, Delete | AgentService.DuplicateAsync, SetEnabledAsync, DeleteAsync | owner, published state | root, sessions | POST /agents/{id}/duplicate, enable, disable, DELETE /agents/{id} | duplicate_agent, set_enabled, delete_agent | review | AgentPagesTests |
| Editor | Get, compare | ManagementAgents.GetAsync | owner, root ID | draft, published | GET /agents/{id}, /changes | get_agent, compare_agent_versions | read | ManagementTests |
| Editor | Post, Save draft | AgentDraftService.CreateAsync, ManagementAgents.SaveAsync | AgentService.Validate, row version | draft, origins, audit | POST /agents, PATCH /agents/{id}/draft | create_agent, update_draft | review | ManagementDraftTests |
| Editor | SaveSkills, Tools.Post | SaveAssignmentsAsync, AgentToolService | ownership, order, grants, revision | draft bindings | PUT /agents/{id}/bindings | update_bindings | review | AgentPagesTests, cross-owner binding |
| Editor | Publish, Discard | AgentDraftService.PublishAsync, DiscardAsync | revision, available dependencies | live state, visitor sessions | POST /agents/{id}/publish, discard | publish_agent, discard_draft | review | ManagementDraftTests |
| Editor | TestSearch, Preview.Get, Session | IWebSearchProbe, IVisitorSessionService | owner, provider, quota | private session, costs | GET /agents/{id}/preview, POST test-search | preview_agent, test_search | review | private preview isolation |
| Embed, transcripts | Get, copy | AgentService.GetAsync, owned conversation query | owner, visibility | snippet, messages | GET /agents/{id}/embed, transcripts | get_embed, list_transcripts | read if allowed | foreign transcript |
| Knowledge | Get, Create, CreateDocumentLibrary, Delete | KnowledgeLibraries | early access, ownership | library and index | GET, POST, DELETE /libraries | manage_libraries | read or review | library isolation |
| Knowledge | AddWebsite, UploadDocument, ImportDocument, SavePastedText, DeleteDocument, DeleteWebsite | KnowledgeLibraries, KnowledgePublicSources | scope, file scan, size, ownership | source, storage | POST, DELETE /libraries/{id}/sources | manage_sources | review | replacement and deletion |
| Knowledge | Visibility, Assignment, Sync, Refresh, Search | KnowledgeAssignments, KnowledgeLibraries | revision, ready state, quota | approvals, retrieval, jobs | PUT /agents/{id}/knowledge and library routes above | review_sources, refresh_source, search_library | review | unapproved source denial |
| Skills | Get, Upload, Post, Preview, Delete | ISkillService | owner, prompt limits | skill files | GET, POST, PATCH, DELETE /skills | manage_skills | read or review | skill assignment isolation |
| Connections | Get, Template, Post, Test, Discover, Delete | IConnectionService | endpoint policy, secret protection | credentials, discovery cache | /connections and test, discover | manage_connections | read or review | ConnectionPagesTests |
| HTTP tools | Get, Post, Advanced, Test, Delete | IHttpToolService | connection owner, request policy | tool, outbound calls | /http-tools and test | manage_http_tools | read or review | HttpToolTests |
| Hosted integrations | Get, Post, CreateKey, RevokeKey | HostedIntegrationService | agent owner, history mode | integration, hosted credentials | /hosted-integrations and keys | manage_hosted | review, secret handoff | HostedIntegrationTests |
| Settings | Get, Save, Remove, Refresh | IAnthropicCredentialService | provider check, write-only secret | model catalog, account | /provider and refresh | manage_provider | trusted handoff | CredentialServiceTests |
| Personal API keys | Get, Create, Revoke, show, copy, test | ManagementKeys | fresh login for issue, anti-forgery, owner | personal credentials | UI only except GET /auth/check | none | link only | ManagementTests |
| Account, development login | Login, Email, Complete, Security, Logout, Google callback and linking | Identity, AccountCredentials | sign-in, verified email | identity | UI only | none | link only | AccountSignInTests |
| Shell, public pages | menu, Help links, editor tabs, dirty checks, password toggles, copy, progress polling | console.js, help-navigation.js | route availability | browser display | UI only | none | navigate | test-help-navigation.py |

## Shared daily allowance

The widget always enforces the UTC daily limit. Under `limits`, `hostedDailyMonitorOnly` controls host-managed history and `managedDailyMonitorOnly` controls Blabbo-managed hosted history. Both default to false. Extra turns can increase costs and count toward the widget limit. Hourly limits remain enforced per server instance. `warnAt` defaults to 80 percent. `tokenWarningBudget` defaults to zero, disabling that warning.

To enable extra Blabbo-managed turns, review the shared allowance and submit only `{"limits":{"managedDailyMonitorOnly":true}}` in a separate draft PATCH or MCP `update_draft` call against the current revision. Combined opt-ins and opt-ins during creation are rejected. Review the draft and publish separately. Set the field to false and republish to enforce the limit again.
