# Hosted integrations

[Blabbo](../README.md) · [Operations](operations.md)

Use this API from a trusted backend. The integration key identifies the integration. Your service authenticates the person making the request, checks membership, and derives the user and workspace UUIDs. Never forward scope headers directly from the browser.

## Configure access

To automate setup, rotation and revocation from a trusted backend, see [Manage hosted integrations](management.md#manage-hosted-integrations).

1. Enable the agent and open **Hosted integrations → New hosted integration**. Choose who stores history. The agent and history owner are fixed for the lifetime of the integration.
2. For tools, select an MCP connection from **Connections**. List the allowed tool names and choose stored credentials or a bearer token supplied per turn.
3. Create a server key and copy it to your backend's secret store. Blabbo shows the key once. To rotate, create a second key, switch your backend, then revoke the old key.

All paths below are relative to `/api/hosted-integrations/v1/{integrationId}`. A route for the other history mode returns HTTP 404.

| Request header | Value |
| --- | --- |
| `Authorization` | `Bearer <integration key>` |
| `X-Blabbo-User` | Nonempty UUID for the authenticated user |
| `X-Blabbo-Workspace` | Nonempty UUID for the authorized workspace |
| `X-Blabbo-Mcp-Token` | Required on turns using per-turn authentication. Supply the raw token. Blabbo adds the bearer prefix when calling MCP. |

### Tool permissions

List a read-only tool by name, for example `get_order`. A tool classified as requiring confirmation needs an entry such as `write:receive_order`. **This is standing approval to execute the tool.** Review the server's annotations and enforce any human approval requirement in your service. The MCP server must authorize each request even when Blabbo has allowed the tool.

Set the workspace argument to the exact input field your MCP tools expect, for example `organization`. Blabbo omits tools missing that field, hides it from the model for eligible tools, and binds the workspace UUID on every call. With stored credentials, the upstream service sees the connection's identity. Use a delegated token when it needs to authorize the individual caller.


### Limit tools for one turn

An authenticated host can add an optional `allowedMcpTools` array to the turn body. Use the exact, case-sensitive names advertised by the MCP server. For example, a purchase-order page might supply `"allowedMcpTools": ["get_order", "get_receipt"]`. For a multipart request, put it inside the `turn` object. The field also works on conversation turns when Blabbo stores history.

Blabbo intersects this list with the integration's configured tools. An omitted or null list uses the integration settings. An empty list disables MCP for that turn and skips discovery. The list accepts up to 100 names of up to 128 characters. Unknown or unapproved names grant no access. Use the raw MCP name for writes as well. The integration's `write:tool_name` approval and the turn's other write restrictions still apply.

Blabbo enforces the result when supplying tools to the model and when executing a tool call. The host backend should compute the list from validated application state. The MCP service still authorizes every call for the current user, workspace and record.

## Host application stores history

Call `POST /api/hosted-integrations/v1/{integrationId}/turns`. Send the messages to include in the model’s context, oldest first, ending with the current user message. Each entry has a `role` of `user` or `assistant` and a `text` value. The request accepts up to 40 entries and 32,000 text characters in total. The agent's configured message limit also applies to the current user message.

```bash
curl --no-buffer "$BLABBO_URL/api/hosted-integrations/v1/$INTEGRATION_UUID/turns" \
  -H "Authorization: Bearer $BLABBO_INTEGRATION_KEY" \
  -H "X-Blabbo-User: $HOST_USER_UUID" \
  -H "X-Blabbo-Workspace: $HOST_WORKSPACE_UUID" \
  -H "X-Blabbo-Mcp-Token: $HOST_MCP_TOKEN" \
  -H 'Content-Type: application/json' \
  --data '{"messages":[{"role":"user","text":"Which parts are in the back room?"}]}'
```

Omit the MCP token header for stored credentials or an integration without tools. Blabbo retains aggregate usage and, by default, up to 30 days of execution metadata in this history mode. Both history modes return an X-Blabbo-Trace-Id response header on streamed turns. Log this ID in your backend to find a response under **Agents → More actions → Conversations**. The ID grants no access. The diagnostic record excludes chat content, tool arguments and results, tokens used for authentication, user IDs and workspace IDs. Recording is best effort and independent of includeUsage. Your host stores the conversation and provides the relevant messages on the next turn.

### Follow up on a list in a knowledge answer

For continuity across tool calls, ordinary replies and documentation answers, send a stable, nonempty UUID in `threadId` from the first turn. Generate a different UUID for each conversation. Save the optional `continuation` string from the final `done` event alongside that thread. Send it unchanged as `continuation` beside `threadId` and `messages` on the next turn. For multipart requests these fields go inside `turn`. Keep sending relevant prior user messages for context. Replace the token after each completed turn and clear it if absent or when resetting the thread.

Treat the encrypted continuation as sensitive conversation data. It may now appear after ordinary replies too. Store it only on the host backend, exclude it from logs and discard it with the conversation. Use the latest successful turn for each thread and serialize concurrent sends. A token can be replayed within its scope until it expires. Blabbo does not store a host transcript or enforce ordering across requests.

The rolling window expires after 30 minutes of inactivity. It binds the account, agent, integration version, integration key, user, workspace and thread. A new agent revision drops document-derived answers from the window. List references have a separate 30-minute lifetime from issuance. Blabbo rechecks source grants and searches current documentation. If an item reference expires, include the item name. Widgets and Blabbo-managed conversations handle this automatically.

Existing requests without a thread still work. For agents that have published knowledge, Blabbo ignores arbitrary historical assistant messages. Without a valid continuation, prior user questions can help with tool-free responses, but cannot establish a verified list or supply context for privileged actions. If the host stores the transcript, it remains responsible for deciding whether earlier messages can still be displayed. See [conversation continuity](conversation-continuity.md).

## Blabbo stores history

Use the same scope headers on every request. Blabbo looks up conversations by integration, user, and workspace.

| Request | Result |
| --- | --- |
| `POST /conversations` | Creates a conversation and returns its ID with an empty message list |
| `GET /conversations` | Lists conversations with messages |
| `GET /conversations/{id}` | Returns the conversation and messages |
| `POST /conversations/{id}/turns` | Streams a reply to a JSON body such as `{"text":"What is outstanding?"}` |

## Read the reply stream

Check the HTTP status, then read `text/event-stream`. Ignore lines starting with `:`, which keep the connection active during waits. Each `data:` line contains a JSON event.

| `type` | Client behavior |
| --- | --- |
| `status` | Display the progress message from `text`. |
| `delta` | Append `text` to the reply. |
| `usage` | Record the optional server-side model usage receipt. |
| `done` | Finalize the reply. |
| `error` | Treat the reply as incomplete and show the error from `text`. |

In either hosted integration history mode, set `includeUsage` to `true` in the turn request to receive a `usage` object for each provider attempt. This includes search rewrites, live lookup planning, grounded answers and ordinary tool rounds. Knowledge receipts may arrive together before the final reply. The default stream is unchanged. Keep these events on your server.

```json
{"type":"usage","usage":{"round":1,"model":"provider-model-id","input":500,"output":60,"read":120,"write5m":40,"write1h":0,"complete":true,"retried":false}}
```

Rounds start at one. Each receipt reports the returned model, uncached input, final output, cache reads and writes by lifetime, all in tokens. A failed model lookup has its own round and may have incomplete counts. The replacement attempt sets `retried` to true. Do not add a separate charge for a tool result already included in a model input. Price each round separately. Treat missing rounds, an interrupted stream, an unknown model or any `complete: false` as incomplete accounting. Usage is independent of reply success and does not include infrastructure charges.

Closing the request cancels the turn. A connection that ends before `done` or `error` is an interrupted turn.

If a stream breaks after an operation may have run, query its result before resubmitting. Canceling the stream cannot undo a committed change.

## Share page context

Enable **Accept page context** in the hosted integration editor. Both hosted turn endpoints accept an optional
`pageContext` object alongside the existing request fields.

```json
{
  "version": 1,
  "page": { "id": "purchase-order", "title": "Purchase order" },
  "entity": { "type": "PurchaseOrder", "id": "c922eb28-c6db-49eb-8be8-1989dcfa5a40", "label": "PO-1042" },
  "data": { "outstandingQuantity": 60 }
}
```

Supply `version` and `page` with `id` and `title`. You can also include an entity, a selection of up to
20 entity references, object-valued `filters` and `data`, and an ISO 8601 `capturedAt` timestamp. Keep the
snapshot under 8 KiB of UTF-8 JSON. A disabled page context setting or invalid snapshot returns HTTP 400 when a
snapshot is supplied.

Capture approved application fields when the user sends a message. In a JavaScript host, use the same
application state that renders the selected record.

```javascript
const pageContext = currentOrder
    ? {
        version: 1,
        page: { id: "purchase-order", title: "Purchase order" },
        entity: { type: "PurchaseOrder", id: currentOrder.id, label: currentOrder.number }
      }
    : undefined;

await fetch("/api/assistant/turn", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ text: draft, pageContext })
});
```

Your backend forwards the snapshot after checking the user's access. A snapshot enables only read-only
MCP tools for that turn, and the MCP server still checks user and workspace permissions. Blabbo
uses the snapshot for the current reply and does not store its payload with the conversation.
Assistant replies can refer to fields from the snapshot. Provide a preview and an option to omit
context when users send a message.

## Chat attachments

Enable attachments on the agent. The [policy](../Blabbo.Core/Runtime/AttachmentPolicy.cs) permits up to five files, 10 MiB each, 20 MiB total, and 1–90 days of retention. Limit PDFs to 50 pages combined per turn. When page overrides are allowed, they can only narrow the agent policy.

### Managed files

[Configure storage and scanning](operations.md#managed-attachments) first. For Blabbo-managed history, upload one file as multipart form data to `POST /conversations/{id}/attachments`. Keep the returned file ID and poll `GET /conversations/{id}/attachments/{fileId}` while the status is `scanning`. Only include `ready` files in a turn.

```json
{
  "text": "Which rows have a quantity discrepancy?",
  "attachmentIds": ["67b9479a-4aef-4ddd-8288-ba9e1df82308"],
  "attachmentPolicy": { "allowedTypes": ["csv", "xlsx"], "maxFiles": 1 }
}
```

Use `GET /conversations/{id}/attachments/{fileId}/content` for the original and `DELETE /conversations/{id}/attachments/{fileId}` to remove it.

### Host-managed files

Hosts that own conversation history can obtain limits from `GET /api/hosted-integrations/v1/{integrationId}/attachment-policy`. Authenticate it with the same integration key and user and workspace headers as the turn API. Keep originals in host-owned storage and call `POST /api/hosted-integrations/v1/{integrationId}/attachment-turns` using the following multipart fields.

- A multipart field named `request` containing JSON with `turn` and optional `policy` properties. The turn has the same fields as the text-turn API. The optional policy can narrow `allowedTypes`, `maxFileMiB`, `maxTotalMiB`, `maxFiles`, or set `enabled` to false.
- One file part per authorized, scanned file. Use its UUID as the field name and its display name as the filename.

The attachment route has the same streamed response as the text route. Attachment turns enforce read-only business tools. A host can also send `readOnly: true` on a text turn when its conversation still contains information derived from attachments.

### Clickable sources

File references use `[[source:attachment-uuid:location]]`. Validate the UUID against the conversation, treat the location as plain text, and render matches as controls that call an authorization-checked host download route and show the cited location. For PDFs, open the file at the cited page.

## Legacy hosted endpoints

Existing integrations using `Blabbo__HostedChat__AgentId`, `Blabbo__HostedChat__HostKey`, and `Blabbo__HostedChat__McpUrl` can continue to call `/api/hosted-execution/v1/turns` and `/api/hosted-chat/v1/conversations` during cutover. Their server sends the legacy bearer secret, the same user and workspace headers, and a short-lived MCP token for each turn.

For legacy stored chats, set `Blabbo__HostedChat__HistoryMode=ReadOnly` after moving new turns to a configurable integration. Use `GET /api/hosted-chat/v1/conversations/export?offset=0` to page through metadata for the authenticated legacy user and workspace. Follow `nextOffset` until it is `null`, fetching each conversation's messages by ID. Use `Disabled` to retire the legacy conversation routes after migration. Existing transcripts remain subject to the owner’s retention policy.

## Shared daily allowance

The widget always enforces the UTC daily limit. Under `limits`, `hostedDailyMonitorOnly` controls host-managed history and `managedDailyMonitorOnly` controls Blabbo-managed hosted history. Both default to false. Extra turns can increase costs and count toward the widget limit. Hourly limits remain enforced per server instance. `warnAt` defaults to 80 percent. `tokenWarningBudget` defaults to zero, disabling that warning.

To enable extra Blabbo-managed turns, review the shared allowance and submit only `{"limits":{"managedDailyMonitorOnly":true}}` in a separate draft PATCH or MCP `update_draft` call against the current revision. Combined opt-ins and opt-ins during creation are rejected. Review the draft and publish separately. Set the field to false and republish to enforce the limit again.

## Visitor feedback

An enrolled agent's owner can turn this on in Analytics. Both hosted integration modes support optional ratings. Keep the integration key and the user and workspace headers on your backend. Bind each returned reference to the signed-in user, workspace, integration and displayed reply. Verify membership again on every vote. Never trust client-supplied identity headers.

| History mode | Stream to read | Reference |
| --- | --- | --- |
| Host application | `POST /turns` | Read `feedbackId` on the final `done` event. Store it alongside your local reply ID. |
| Blabbo | `POST /conversations/{id}/turns` | Read `feedbackId` on the final `done` event. Keep the reference for the matching reply in your application. |

All paths above are relative to `/api/hosted-integrations/v1/{integrationId}`. The optional field can be absent. Hide rating controls then. Never substitute a trace ID. The older single-host routes do not issue these references.

Show a notice before submission. Ratings and optional comments are visible to the workspace owner, expire 30 days after the reply, and should contain no private details. Limit comments to 500 characters. Use the same endpoint for both modes, with the original authenticated user and workspace.

```sh
# Host application history, with a comment
curl -i -X POST "https://blabbo.dev/api/hosted-integrations/v1/$INTEGRATION_ID/feedback/$FEEDBACK_ID" \
  -H "Authorization: Bearer $INTEGRATION_KEY" \
  -H "X-Blabbo-User: $HOST_USER_UUID" -H "X-Blabbo-Workspace: $HOST_WORKSPACE_UUID" \
  -H 'Content-Type: application/json' -d '{"rating":"down","comment":"Please include the return window."}'

# Blabbo-managed history, using the reference from that conversation's done event
curl -i -X POST "https://blabbo.dev/api/hosted-integrations/v1/$INTEGRATION_ID/feedback/$FEEDBACK_ID" \
  -H "Authorization: Bearer $INTEGRATION_KEY" \
  -H "X-Blabbo-User: $HOST_USER_UUID" -H "X-Blabbo-Workspace: $HOST_WORKSPACE_UUID" \
  -H 'Content-Type: application/json' -d '{"rating":"up"}'
```

Send only `rating` and an optional `comment`. A new vote replaces the previous vote. An omitted or null comment leaves existing text unchanged, an empty string clears it, and `{"rating":"remove"}` clears both. No transcript, tool token or page context is needed. A successful write returns 204. Handle 400 for malformed input, 401 for invalid authentication, 404 for unavailable or expired references, 413 for oversized requests and 429 for rapid submissions. Avoid automatic retries on 429. The request body is limited to 4 KiB.
