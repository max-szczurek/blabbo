# Operate Blabbo Help

Blabbo Help is the documentation and settings assistant for blabbo.dev. Its source is [the Blabbo user manual](user-manual.md). The signed-out copy at [blabbo.dev/help/user-manual.md](https://blabbo.dev/help/user-manual.md) is built from that same file.

## Corrective plans (Phase 8D.3)

For existing agents, the private plan endpoint accepts `corrections` to list current findings and `correct` to prepare a checklist review for selected finding IDs. Both use the same owner-scoped diagnostics as Diagnose. Neither writes a workflow. The server orders prerequisites, keeps unrelated progress and reopens preview. Checklist approval rechecks the finding descriptions and effective progress in the workflow transaction. A new checklist uses a null previous version. Revisions retain the previous snapshot for recovery.

Guided edits require distinct approval cards. The decision rechecks the next unfinished step, including automatic progress. Hosted guidance limits the catalog and resolved target to the selected agent and accepts only creation or key issuance, one per review. Backend verification remains manual. There is no automatic execution or migration.

## Read-only diagnostics (Phase 8D.1–8D.2)

The Diagnose button sends a private question for the selected root. AccountHelp applies its usual session, sign-in, owner and usage checks. AgentDiagnostics reads the published and working revisions, saved model catalog, UTC usage, knowledge eligibility and grants, integration key presence and enabled tool bindings. No target credentials are decrypted and no target service is contacted. The tool-free Haiku call receives only the question and available section headings. Its output can move one section to the top. Invalid replies or streaming failures leave the default order intact. The server renders the entire report without entering proposal or plan execution. Usage and private Help history still apply. No migration is required.

## Plan revisions (Phase 8C.1–8C.3)

Migration 0033 adds a nullable PreviousPlanJson column to HelpWorkflow. Only the goal, ordered kinds and raw step states of the previous approved checklist are retained for recovery. Manual saves clear it. Removing the workflow deletes it. Rollback can leave this column in place.

The authenticated plan endpoint accepts revise, restore and decision. Revision requests use the metered Haiku path with a single checklist tool. The server validates the step catalog and computes progress. Restore bypasses the model. Both create a ten-minute review held in the current Help session. An explicit decision uses its ID and plan version. Approval rechecks the owner, selected agent, version and effective states and writes a revise event inside the workflow transaction. The agent approval path is separate. A restart or a superseding proposal requires a fresh review.

## Guided execution (Phase 8B)

Continue reads the owner’s current plan. The server derives the next prompt from the working settings and step catalog. Guided questions carry a plan version and step kind. The server checks the first unfinished step, restricts proposals to its operation, and rechecks the version inside the approval transaction. A conflict requires a fresh review. A successful guided model, instructions, appearance or tool edit records completion in the same transaction. Measured steps still derive from saved facts. Preview, installation and hosted checks require human confirmation. No plan goal, private instructions or credentials are added to the guided model context automatically.

## Saved plans (Phase 8A)

Migration 0032 adds HelpWorkflow, HelpWorkflowStep and HelpWorkflowEvent. The owner and selected root identify one checklist. The empty agent GUID is the separate New agent slot. The creation decision compares the captured plan version and binds the plan in the draft transaction. Agent deletion clears the plan. Removing a plan cascades to steps and events. A rollback can leave the additive tables in place.

The signed-in plan endpoint uses the same private Help reference, original viewer, site and active owner checks as My agents. Reads recompute automatic progress from the working version. Manual states and edits require the current plan version. Events contain action, step kind and time, without prompt text. The goal is stored as entered. The suggestion call receives the goal and permitted step names only and uses normal Haiku metering. It cannot call a management tool. A suggestion alone writes nothing. Plans are independent of temporary chat history and do not store approvals.

For release verification save a private plan, mark one manual step done and another blocked, navigate to Knowledge, return to Agents, refresh and inspect the same plan. Verify settings and publication are unchanged. Test the New agent transfer and abandonment with the isolated AccountHelp tests. The navigation fixture also recreates the iframe and checks browser storage.

## Signed-in My agents mode

The documentation prompt below applies only to manual chat. My agents uses AccountHelp and the authenticated site session. This path requires the configured public Help agent, its bound Help reference, same-origin browser context and the active owner cookie. The selected ID is scoped to that owner. The site pays for Haiku and the normal Help turn limits apply. Compare settings loads the saved editor fields through an owner-only endpoint with no Claude call. Only a request with explicit one-time text sharing includes the effective instructions and description or permits proposals for these fields. Haiku can request a draft review with propose_draft. The server validates the requested fields, computes the diff and keeps one pending proposal for ten minutes. The decision endpoint requires the same Help session and owner, consumes the proposal once and rechecks the draft and published versions before saving. Check help.draft.approved in ManagementEvent for successful saves. There is no personal key, external tool loop or visitor transcript. Only the last four completed exchanges for one agent are retained in the temporary Help session.

Owners with early access can also request one reviewed action at a time with `propose_knowledge`. The server resolves the catalog in the owner account and rechecks the agent and library versions inside the approval transaction. Look for `help.knowledge.add_page`, `help.knowledge.assign` and `help.knowledge.approve` in ManagementEvent. Page indexing runs on the existing knowledge worker. No visitor access changes until a separate publication. The Help agent itself and its manual slots are excluded.

For evaluation, ask which assigned documents are live, which agents use a library and why a private file works in preview. Verify that questions alone produce no review. Ask to approve one file and inspect the reviewed version, draft impact and unchanged visitor access. Decline and check for no changes. Replace the file before accepting a second proposal and verify rejection. Ask again and accept a fresh proposal. Confirm the other file stays private and publication still requires its own review.

**Publish, enable, disable and delete** use propose_lifecycle only for the selected, owner-controlled agent. Blabbo Help itself is excluded. Each single-use decision rechecks the published and draft versions, access summary and hosted integration impact under the same transaction as the change. The model receives no extra private instructions from the publication comparison. Check help.agent.publish, help.agent.enable and help.agent.disable in ManagementEvent. Publication preserves availability. Enabling and disabling preserve private drafts. Deletion requires a disabled root and exact name confirmation on the decision endpoint. A mismatch consumes the review. The normal soft-delete operation and help.agent.delete audit event commit together. See the [Phase 7 verification checklist](phase-7-verification.md).

**Hosted integrations** offers only propose_hosted in the signed-in picker. Each creation, issuance and revocation requires its own single-use review. The decision rechecks the account, agent, integration and key metadata in a serializable transaction. Audit operations help.hosted.create, help.hosted.issue and help.hosted.revoke identify the integration for creation and the key for issuance and revocation. Only the no-store issuance response contains a new secret. The widget presents it in a separate masked dialog and clears it on dismissal or page exit. If delivery is interrupted, check the integration and revoke the lost key.

**Shared resources** uses a dedicated signed-in picker context and the shared_skill, shared_connection and shared_http proposal tools. Only the owner’s resource names and connection types enter the catalog. Changes affect existing users immediately. Review affected agents and hosted integrations, then recheck ownership, dependencies and the exact change under the decision transaction. The configured Help agent and its drafts are protected. The editor handles credentials and deletion. Successful approvals record help.shared_skill, help.shared_connection or help.shared_http with a create or update suffix.

The shared_probe review binds one test or MCP discovery to the current owner and a fingerprint of the saved connection. The decision consumes the review once and records help.connection.test or help.connection.discover before dispatch. These events indicate approved attempts. Check connection status for the outcome. Testing MCP lists tools without updating snapshots. Discovery refreshes snapshots. Help renders bounded excerpts as text outside model history. No tool invocation or assignment occurs.

Existing agent reviews support propose_binding for one skill, HTTP tool, discovered MCP tool or MCP connection removal. The model receives names only for available resources. The server resolves ownership, checks the saved assignment and catalog versions again, and writes only the requested assignment category through the management services. New tools require confirmation. Look for help.binding events. The platform Help agent cannot edit its own bindings.

New agent mode uses the empty GUID as a picker value. Only propose_create_agent is offered. The server binds the requested settings and optional ready library to one session review, rechecks the catalog and name, then creates a disabled draft, its preview assignment and a help.agent.create event in a single transaction. A successful decision returns the real agent ID for Open editor. Publication and visitor grants are excluded.

Verify My agents on a signed-in page. Ask about model choice and compare with Open editor. Switch back to docs and confirm the private exchange disappears. Verify no picker in signed-out Help or a regular widget. Run AccountHelpTests via the PrivateHelp test name and the Help navigation browser check.

## Configure the agent

In the Blabbo owner workspace, use a dedicated **Blabbo User Manual** library. Upload the Markdown from the deployed revision and wait for **Ready**. Record the revision and SHA-256 of the uploaded file in the release verification. Keep additional knowledge private and outside this library.

Create **Blabbo Help** and configure its draft as follows.

| Control | Value |
| --- | --- |
| Default model family | Haiku |
| Use only the default model family | On, with the optional model pin empty |
| Let visitors choose a model | Off |
| Knowledge | Blabbo User Manual only |
| Require an assigned source for answers | On |
| Tools, connections, skills and hosted integrations | None |
| Web search, chat attachments and developer session IDs | Off |
| Allowed origins | `https://blabbo.dev` |
| Title, icon and position | Blabbo Help, Help, bottom right |
| Visitor, IP and daily turn limits | 8 per visitor per hour, 12 per IP per hour, 40 per day |

Use this system prompt.

> You are Blabbo Help. Walk users through Blabbo configuration using only the Blabbo user manual. Give concise steps with exact screen and button names. Explain checks and save, publish, or enable steps when needed. Ask for clarification when needed. Say when the manual does not provide an answer. You cannot see or change any account or settings. For requests to make a change, explain the steps without claiming to have acted. Never ask for credentials or reveal secrets.

Use a short welcome message that tells visitors what they can ask and reminds them to leave out passwords and keys. Set per-visitor, IP and daily limits appropriate for sharing the deployment's knowledge capacity with other agents. Open **Preview** and make sure the manual can answer a known question. Turn on **Allow selection for visitors** for the manual, save its **Allow visitors to use** approval on the agent, and publish the draft. Keep the shared-layout embed off until the published verification succeeds.

## Manual revision

The Phase 4 refresh published the manual from `71631b8b1ccc126bb3a710e99e15f6080fd32998` in the dedicated **Blabbo User Manual · 71631b8** library. The verified file SHA-256 is `1754127e69140454045d46ac46fa1b074d1742ad207a0cc11525f7364ad9ba8f`. The launch library was detached and retained for rollback. When checking a refresh, ask about hosted key rotation, then ask which status the revoked key returns (401) and whether personal keys remain active (yes).

The launch upload uses the manual from `29f82e0730ea55bb44456a62122e4a85e358f8a3`. Its SHA-256 is `4fd2dac1e9b75383434c800a88b8dc99271d8a2cf8fe8f272e9b890ddab78003`.

## Deploy the site launcher

The app settings `Blabbo__Help__AgentId` and `Blabbo__Help__Enabled` control the shared-layout embed. Configure the ID of the published public agent and set the switch to `true` to show it. Reopen Help after navigating in the same tab to read the conversation. Only an opaque reference goes in session storage. A server record binds it to the site session and current identity until 30 minutes of Help inactivity. New chat, signing in or out, switching accounts, restarting the server or changing instances can start a fresh conversation. Blocking storage limits continuity to the current page. The app may retain stored transcripts according to the [privacy policy](https://blabbo.dev/privacy).

Verify the live revision in [health](https://blabbo.dev/health). Open signed-out and signed-in pages, including a narrow mobile viewport, and check the bottom-right launcher. Ask a supported question and look for a manual citation. Verify Haiku is used and there is no model picker or tool action. The **User manual** link is in the chat header and site footer. If the launcher cannot load, **Get help** opens the manual directly.

Roll back the launcher by disabling `Blabbo__Help__Enabled`. To also stop direct visitor chat, use **Disable** for Blabbo Help in the dashboard.

## Maintain suggested screens

The site generates destinations from [BlabboSitemap](../Blabbo.Web/Help/BlabboSitemap.cs) and the account-authorized Razor page model. The Help iframe matches phrases from each new user question locally and suggests up to two keys. The [site shell](../Blabbo.Web/wwwroot/js/help-navigation.js) resolves those keys to navigation links. URLs and account IDs stay in the parent page. No model instruction, manual reindex, extra provider request or database change is needed to update the map.

When adding a screen, register a named destination, label and lower-case search phrases. Use server-generated page paths and a stable section ID. Add a selection step for ambiguous resources. Link to a GET view only. Never include credentials, callbacks or form actions. Keep the normal authorization checks on every destination.

Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~HelpNavigationTests` and `python3 scripts/test-help-navigation.py`. Check the live editor with “Where do I change my model?” and “How do I add a knowledge source?” Verify the tab, library picker and signed-out sign-in return link. Same-page editor links retain the draft. Follow a cross-page link and reopen Help to verify the transcript. Sign out and verify the transcript is unavailable, including after Back.

## Update the manual

Update [the manual](user-manual.md) in the same PR as the feature. A manual-only edit also triggers deployment. The public link and the sync worker read the same embedded bytes. On startup, the worker skips an already active SHA-256. Otherwise it writes only to the detached library, waits for indexing and verifies Bedrock can retrieve the exact new object. It checks the public revision before each change. A single database transaction replaces the Help assignment and visitor grant. The previous library stays indexed until the next update needs that slot.

### Enable rotation

1. Reserve two dedicated libraries in the Help owner account, each with one visitor-eligible upload named `user-manual.md`. Start with both Ready. Assign and approve just one on the published, enabled Help agent with knowledge required. Leave the spare detached. Neither library can be shared with another agent.
2. Check both source IDs, original object filenames and approval versions against trusted uploads. Set `Blabbo__Help__ManualSlots` to `source-guid:object-guid-without-dashes:approval-version,source-guid:object-guid-without-dashes:approval-version`. Omit the filename extension. These initial pins remain fixed as the worker creates versioned objects. Never pin an unreviewed upload. This worker is specific to blabbo.dev.
3. Check [health](https://blabbo.dev/health). The deployment workflow checks the public file digest against `manualSha256` and waits up to 15 minutes for `helpManual` to reach `published` or `current`. This is a startup result for that instance. During indexing, `previousManualVerified` reports whether Bedrock returned content from the still-approved file. A null means the probe hasn't run or missed a short indexing window.

### Recovery

A failed verification step leaves the app deployed. Inspect the detached library for indexing failures and use **Retry sync** after the cooldown. The worker rechecks failed or blocked rotations every two minutes. For `blocked`, check the revision, outstanding Help drafts, assignments, eligibility and source pins. Resolve drafts normally. Owner uploads are never automatically adopted. If an upload was interrupted, restart the same release to resume. For a superseded interrupted upload, disable rotation and repair the spare before reconfiguring it.

To stop automation, remove the slots setting and restart. To roll back the manual, revert the Markdown and deploy again. A matching indexed managed copy can be reused after verification. For emergency manual recovery, stop rotation, approve the retained library in Help and publish only the intended changes. Confirm a cited answer before re-enabling rotation.
