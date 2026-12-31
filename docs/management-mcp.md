# Manage Blabbo with MCP

Use a trusted desktop or backend client that supports Streamable HTTP and a bearer header. This endpoint manages the owner's account. It is separate from connecting a visitor agent to an external tool server. Blabbo Help uses separate session checks and requires explicit review before saving a draft.

1. In [Personal API keys](https://blabbo.dev/Settings/ApiKeys), create a dedicated expiring key. Save it immediately in the client's secret store.
2. Set the server URL to `https://blabbo.dev/mcp`. Configure the client to inject `Authorization: Bearer <personal key>` on each request. Keep credentials out of prompts, tool arguments, URLs and logs. Browser requests are restricted to the configured Blabbo origin. Signing into the website alone does not authorize MCP.
3. Require confirmation in the client before changes, external calls or billable actions. **The server executes authorized calls immediately.** The key grants full account management, including deletion and private transcript access. Review what the client sends to its model. Treat retrieved text as untrusted.
4. Connect and run `tools/list` for the available tools and their argument schemas. The server is stateless. Each request checks the key and derives the account. Revoke the key in Settings when finished.

## Change an agent title

The following are `tools/call` parameters. Replace placeholders with actual values. Read `structuredContent` for `status`, `data`, `etag` and `replayed`. The same object appears in text content.

1. Find the agent in `data.items`. Read its settings and save the exact returned `etag` string, including any quote characters.

```json
{"name":"list_agents","arguments":{"page":1,"size":20}}
```
```json
{"name":"get_agent","arguments":{"agentId":"<agent UUID>"}}
```

2. Check for existing draft edits. After confirmation, save only the title. Arrays supplied in a patch replace existing arrays.

```json
{"name":"update_draft","arguments":{"agentId":"<agent UUID>","ifMatch":"<etag from get_agent>","requestId":"<new UUID>","body":{"appearance":{"title":"Product support"}}}}
```

3. Read `get_agent` again. Check `draft` and `published`. Review `compare_agent_versions`, `get_bindings` and `get_knowledge` with the same agent ID where applicable. Review write-only instructions in the console. **Publishing applies the entire draft**, including other pending edits and visitor approvals. Ask for approval for that revision.

```json
{"name":"publish_agent","arguments":{"agentId":"<agent UUID>","ifMatch":"<reviewed draft etag>","requestId":"<another new UUID>"}}
```

4. Verify `get_agent` shows the new published title and no pending draft. Publishing preserves the enabled state. New agents start disabled.

## Coverage and recovery

Discovery includes agents, knowledge sources and approvals, skills, connections, HTTP tools, hosted integrations, provider status and transcripts. Account features and early-access checks still apply. Use the console for credential entry, personal key administration, hosted secret issuance and file uploads. See the [management API](management.md) for field meanings, per-resource revisions and retry rules.

- Reuse a request UUID only for the identical retry. Check current state before repeating an external action. Some actions reject replays with 409.
- On a tool error inspect `isError` and `structuredContent.status`. A 412 means the revision changed. Read and review again before a new write. A missing or inaccessible agent returns 404.
- For HTTP 401 check the personal key and expiration. For 403 check the browser origin. For 429 wait a minute before retrying.
- To verify connectivity from the console, use **Test MCP publishing** in the one-time key dialog. The check creates and removes a temporary disabled agent without calling a model.

## Change one source approval

Call `get_knowledge` with agentId. Review the library, source, version and status in data.sources. For a single assigned source use `set_source_approval` with agentId, the returned quoted etag as ifMatch, a new UUID as requestId and a body like this.

~~~json
{"sourceId":"22222222-2222-4222-8222-222222222222","sourceVersion":2,"approved":true}
~~~

Read again to verify draftApproval and visitorAccess separately. False removes the draft approval for this agent. Publication and enabling are separate reviews. If the revision or source changed, stop and review the latest state. Use `update_knowledge` only for a complete selection, including every retained assignment and approval. The deprecated `set_source_visibility` tool remains for v1 compatibility. False immediately withdraws the source across agents. True never approves.

## Shared daily allowance

The widget always enforces the UTC daily limit. Under `limits`, `hostedDailyMonitorOnly` controls host-managed history and `managedDailyMonitorOnly` controls Blabbo-managed hosted history. Both default to false. Extra turns can increase costs and count toward the widget limit. Hourly limits remain enforced per server instance. `warnAt` defaults to 80 percent. `tokenWarningBudget` defaults to zero, disabling that warning.

To enable extra Blabbo-managed turns, review the shared allowance and submit only `{"limits":{"managedDailyMonitorOnly":true}}` in a separate draft PATCH or MCP `update_draft` call against the current revision. Combined opt-ins and opt-ins during creation are rejected. Review the draft and publish separately. Set the field to false and republish to enforce the limit again.
