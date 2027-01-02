# Blabbo user manual

Blabbo lets you configure a Claude agent, test a private draft, and publish it as a chat widget or serve it through your own application backend. The account that owns the agent supplies the Anthropic API key. This manual covers the workspace at [blabbo.dev](https://blabbo.dev/Welcome). Navigation labels may vary when a feature is unavailable on your account.

## Contents

- [Quick answers for common settings](#quick-answers-for-common-settings)
- [Create and secure your account](#create-and-secure-your-account)
- [Manage personal API keys](#manage-personal-api-keys)
- [Set up your Anthropic key](#set-up-your-anthropic-key)
- [Create, preview and publish an agent](#create-preview-and-publish-an-agent)
- [Configure models and web search](#configure-models-and-web-search)
- [Write instructions and use skills](#write-instructions-and-use-skills)
- [Build a knowledge library](#build-a-knowledge-library)
- [Approve knowledge and publish it](#approve-knowledge-and-publish-it)
- [Connect MCP servers and HTTP APIs](#connect-mcp-servers-and-http-apis)
- [Build an HTTP tool](#build-an-http-tool)
- [Choose tools for an embedded agent](#choose-tools-for-an-embedded-agent)
- [Embed chat on a website](#embed-chat-on-a-website)
- [Configure chat attachments](#configure-chat-attachments)
- [Use a hosted integration](#use-a-hosted-integration)
- [Inspect history and operate safely](#inspect-history-and-operate-safely)
- [Troubleshoot common problems](#troubleshoot-common-problems)
- [Glossary](#glossary)

## Quick answers for common settings

**When does Blabbo Help learn about a new release?** The public user manual updates with the deployment. Blabbo Help keeps answering from the previous manual while the new copy is indexed. It switches only after the new file is ready and retrievable. If indexing fails, the previous manual stays available. Open **User manual** in Help for the latest deployed text. This automation applies only to Blabbo Help. Your own uploaded documents still require visitor approval and publication.

**Where do I add an Anthropic API key or refresh the model catalog?** Open **Settings → Anthropic API key**, enter your Anthropic API key, and choose **Verify and save**. Under **Settings → Models**, choose **Refresh models** to recheck model availability. The key field is write-only. Keep the key out of chat.

**How do I throw away an unpublished draft and return to the published settings?** Open the agent, expand **Review and publish**, expand **Discard private changes**, and select **Discard draft**. This is available when there is a published revision to keep. Publishing the draft would apply its changes.

**How do I stay on the newest available Claude model in a family?** In **Agents → Edit → Model**, pick the **Default model family** and leave **Pin to a specific model id (optional)** blank. Blabbo selects the current available model in that family. To block fallback to other families, enable **Use only the default model family** and turn off visitor model selection. A locked agent reports temporary unavailability when the family is unavailable.

**How do I give visitors a choice between Haiku and Sonnet?** In **Agents → Edit → Model → Model options**, turn on **Let visitors choose a model** and select Haiku and Sonnet under **Allowed families**. Keep **Use only the default model family** off. Choose **Save draft** and **Publish draft**. The picker appears in the published widget.

**How do I start a private preview?** Open **Agents → Edit**, save the changes with **Save draft**, and select **Show preview**. The dashboard **Preview** action can also open a private test. Start a fresh conversation with **New chat** to test a setting without previous messages.

### Ask about your saved settings

Sign in, open Blabbo Help, select **My agents** and choose an agent. You can also type “List my agents” in documentation mode. The picker shows each agent’s publication or enabled status. If you have one agent, Help selects it automatically. No personal API key is required.

Try “Which model do visitors get and can they change it?”, “What changed in my draft?”, “Which tools require confirmation?” or “How many indexed sources are approved?”. Help reads saved settings again on each question. Save local edits first. A disabled agent may still have a published version. **Open editor** opens the selected agent in a new tab. **Back to docs** returns to manual questions and citations.

### Find a recent Help chat or resume a checklist

Open **Blabbo Help → My agents → Recent Help chats**. Choose **Turn on history** to keep future eligible exchanges for existing agents. History starts off. It covers the signed-in owner’s private Help chats. Documentation chats, anonymous sessions, visitor conversations, shared resources and hosted integration setup are separate. Never paste credentials. Messages that look sensitive, long exchanges and one-time instruction sharing may be omitted. A change request leaves a review reminder without its approval controls.

- Look for the first retained question, the opening line of the latest saved answer, the date and the exchange count. These previews use encrypted history and make no AI request. Choose **Open chat**. The saved transcript is for reading. Repeat any details you want Haiku to use in your next question. **New chat** starts a fresh session.
- Choose **Resume plan** to read the selected agent’s current checklist and continue at the next unfinished step. This works with history off, after signing back in and even if the original chat is gone. Review each action again before approving. A completed checklist stays complete.
- From a knowledge test, choose **Return to Blabbo Help** to reopen the agent’s plan. A saved chat can link back to the test’s latest result. The test page checks current permissions and expiration. Opening the link does not run a comparison.
- History keeps up to 30 encrypted chats, each with the latest 20 eligible exchanges, for up to 30 days from its first saved exchange. **Delete** removes a single chat. **Clear history** erases all saved chats and leaves history on. **Turn off and erase** stops saving and removes saved chats. Your plans, tests and visitor conversations remain separate.

### Ask about performance in My agents

Sign in, open **Blabbo Help → My agents** and select an existing agent. For duplicate names, compare the last eight characters shown in the picker with the agent ID in its editor URL. Help uses the selection for every report. Switch the picker to change agents. Ask one performance question at a time outside guided execution.

| Try asking | What to check |
| --- | --- |
| “Show widget traffic for the last 30 days” | Accepted turns, citation rate, latency, usage and the previous period when available. |
| “Why were requests blocked?” | Recorded quota rejections by reason, plus today’s shared allowance. Hourly limits also apply. |
| “How much did this agent cost?” | An estimate from up to 500 retained diagnostics across all traffic. Check the number with known prices. This is a sample, not an invoice. |
| “Which questions went unanswered?” | Reasons and counts. Choose **Open report** for questions the workspace can still display. Host-managed history supplies counts only. |
| “Which sources were cited most in preview?” | The five most cited observed sources and how often they were retrieved and selected. Visitor results require current approval. |
| “How helpful were the answers?” | The last 30 days of eligible replies, participation and helpful ratings for agents enrolled in feedback. Comments stay on the feedback page. |

**Open report** opens the corresponding filtered view. Analytics defaults to visitor traffic over seven UTC days. You can request 7, 30 or 90 days, widget, Blabbo-managed or host-managed mode, and specific traffic such as preview or regression. The 90-day view has no prior period. Knowledge gaps and source performance use their own diagnostic retention window. If collection is off or incomplete, missing measurements do not establish that no one used the agent.

These reports use existing measurements. They do not invoke a model, run a test, change settings or grant visitor access. Use **Back to docs** for general instructions.

### Turn a finding into a private test

For example, ask “Which questions went unanswered in previews?” Compare **open occurrences** with **reviewed or dismissed**. Two occurrences of the same question can form one group. Closed occurrences do not prompt another fix. Host-managed history supplies counts only. Operational problems are listed separately.

1. Choose **Review improvement** on a fresh report with a finding. Check the evidence, current goal and proposed steps. **Cancel** leaves your checklist untouched. **Approve checklist only** saves the plan. It may reopen checks, and retains existing steps. It gives Help no permission to change the agent.
2. Choose **Continue plan**. For a gap, review the instructions and source coverage. Ask for the exact draft edit you want. Approve the displayed diff only if it matches. Use **Share instructions and description** only if needed. For cost or capacity, check the model or limit before proposing an edit.
3. If documentation is missing, give Help a trusted public HTTPS page and a new library name. Review indexing before sending the external request. Request and approve assignment separately. For a file, use **Open editor** and upload it under Knowledge. Mark the source check done after assignment and wait for Ready. Visitor access, publishing and enabling each require separate decisions.
4. With knowledge access, enter a **Test name** (up to 100 characters), a **Synthetic question** (up to 200 characters) and choose **Cited answer** or **Fallback**. Leave out personal data and secrets. **Review test** shows the details. **Save test only** stores a private test without running it. Choose **Mark done** to advance.
5. Select the saved test and **Review comparison**. Check the question, expected behavior, model, target and separate model and retrieval estimates. **Approve paid run** sends one isolated turn to the configured providers. It uses the draft when present and otherwise the published configuration. It uses private knowledge access and cannot call tools. Provider costs vary. **Cancel** makes no request. Choose a numbered citation in Help or expand **Sources** to inspect the supporting document and excerpt. **Open saved test** shows the last result, including retained evidence when available. Check the citations yourself even if the test passes. A private pass does not establish visitor access.
6. Use private preview to check related questions. Marking a step done tracks your progress only. Reopen the plan after navigation. If the report, settings or sources changed, or ten minutes elapsed, refresh the evidence and request a new review. After an interrupted run, check the saved result before paying for another run.

### Diagnose an agent without making changes

Sign in, open **Blabbo Help → My agents**, select an existing agent and click **Diagnose**. You can also ask “Why isn't my agent answering questions from my documents?” or “Diagnose my hosted API setup.” Finish any open review or guided step first. The report uses saved settings. It never publishes, enables, approves sources, changes your checklist or runs external connection tests.

- **Availability and widget.** A disabled agent can still be tested privately. Visitors need an enabled, published agent. Draft changes only reach visitors after publication. An embedded widget needs the exact allowed site origin. A hosted backend does not.
- **Knowledge.** Compare the published and draft findings. A source that works in private preview may have no visitor approval. Check processing status, review the current version, approve only material suitable for visitors and publish when ready. A replaced file may need fresh approval even if other files still work.
- **Hosted API and tools.** For a hosted backend check the integration and active keys. Ignore a missing integration if you only use the widget. Connection findings use saved test results. An MCP connection also needs selected tools. Run a separate connection test if you need to confirm current reachability.
- **Models and limits.** Help checks credential status and the last saved model catalog, without testing your key. Daily usage resets at midnight UTC. Hourly caps are configuration values, not live session or IP usage.

The check uses one Help turn. Haiku receives the question and section names to prioritize the answer. Blabbo supplies the findings and fixes. Keep secrets out of your question. Run the check again after making changes to refresh the report.

### Turn diagnostic findings into a corrective plan

1. In **Blabbo Help → My agents**, select an existing agent. Choose **Plan fixes** or type “Create a corrective plan.” Help checks current settings again. You can start here without running **Diagnose** first.
2. Select only the findings relevant to your goal. For example, choose **Check hosted integration** for backend access. Leave widget sites unchecked if you do not embed a widget. Publication and enabling are separate choices.
3. Choose **Review corrective plan**. Compare the proposed goal, order and progress against your saved plan. Existing steps remain. Help can reopen completed checks and add prerequisites. Visitor access includes assignment and indexing checks. Enabling includes a publication check. Private preview is always included.
4. **Approve checklist only** saves the checklist. It grants no permission to apply a fix. Cancel or keep the existing plan to leave everything unchanged. Reviews expire after ten minutes. If settings or progress change, generate a fresh review.
5. Choose **Continue plan**. Give Help the details for one change. Review the specific agent and proposed change. Decline to leave it unapplied. Publishing and enabling each require a separate review. For checks in Settings, the editor or preview, perform the check yourself before marking it done.
6. During the hosted step you can ask “Create a disabled integration named Portal for Support Buddy using Blabbo history.” Creation issues no key. Request a key separately by integration name and key label. Approve issuance only when ready to store the one-time value securely on your server. Verify the backend before marking the step done. For revocation use **Hosted integrations**.

Run **Diagnose** again to check current findings. A completed checklist does not establish that external services work.

### Create and resume a plan in Blabbo Help

Sign in, open **My agents** and select an agent or **+ New agent**. Expand **Create a plan** or type “Create a plan to launch a support widget using our documentation.” With several agents, choose the intended one first.

1. Enter a short goal (up to 200 characters). Leave out credentials, private documents and personal details. **Suggest steps** sends the goal to Haiku. You can also build the checklist yourself.
2. Review the order. Use **+ Add a step**, the up arrow and the remove button to choose two or more steps. **Save plan** stores the goal and checklist in your workspace. This does not create, change or publish an agent.
3. Expand **Plan** to see progress or ask “What’s next?” For a manual task, choose **Done**, **Blocked**, **Pending** or **Skipped**. Changes save immediately. Use **Edit** to revise the goal or steps. Steps you keep retain their progress.
4. **Auto** steps reflect saved facts. Help checks for a draft created from New agent, assigned libraries, library readiness, at least one current visitor approval, allowed sites, publication without pending edits and enabled status. A missing prerequisite can block a step. Use **Refresh** after editing elsewhere or waiting for indexing. Changes outside Help can reopen an automatic step. **Skipped** bypasses only checklist tracking. Choose **Recheck** to track an automatic step again.
5. Choose **Continue plan** or type “Continue my plan” for guidance on the first pending or blocked step. Help checks saved settings again. When invited to reply, describe one change, such as “Change the widget title to Support desk.” Help sends the current step label with your usual private request and settings. Review the exact changes. Approving a guided model, instructions, appearance or tools edit also finishes that review step. Declining leaves it open. Use **Exit guidance** before asking for unrelated edits.
6. Use **Recheck** after resolving a blocker. If the plan or settings changed while a review was open, check the latest values and request a fresh review. For a manual task such as preview, follow the link, perform the check, then choose **Mark done**. Each approval covers only the displayed change. A plan cannot grant permissions, run a test, publish or enable anything. For example, marking preview testing done records your own assessment.
7. Return to **My agents** after navigation, refresh or a new sign-in. Select the entry marked **Plan** and expand it. One plan is saved per agent. The separate **+ New agent** plan moves to the next draft you approve through Help in that slot. Creating an agent directly in the editor does not move it.

**New** resets chat and keeps saved plans. Unsaved checklist edits can be lost on navigation. If another tab changed a plan, review the refreshed version before retrying. **Abandon → Remove plan** clears the checklist and its tracking history without undoing agent changes. Deleting an agent also clears its plan.

### Revise a saved plan

In **My agents**, select the agent, then ask “Revise my plan to use a hosted API instead of a widget. Keep the library and repeat private preview.” You can also expand the checklist, choose **Revise plan**, describe the change in up to 200 characters, and choose **Suggest revision**. Haiku receives the request, saved goal and step names. Leave credentials and personal data out.

Read both goals and the numbered comparison. **Keep** preserves progress even when the position changes. **Add** introduces a step. **Remove** drops it from the checklist only. **Reopen** means a completed check needs another pass. For example, adding tools can reopen preview testing while keeping a completed appearance review. Automatic checks use the current saved configuration.

- **Keep existing plan** discards the proposal. Closing the panel or refreshing does not approve it.
- **Approve revised plan** saves the displayed checklist only. The agent, visitor access and publication state stay unchanged. Continue the plan to review actual changes separately.
- **Review previous plan** proposes restoring the prior goal, order and manual progress. Check for later progress you would lose before approving. One previous version is retained. Saving a manual edit clears this recovery copy.
- Reviews expire after ten minutes. If another tab changes the plan, refresh and request a new comparison.


### Review a proposed change

In **My agents**, try “Change the widget title to Customer support” or “Set the output limit to 1200 tokens.” Help can propose all 36 draft settings, including the name, description, instructions, model families and pin, visitor model selection, output tokens, web search and domain filters, allowed origins, external session ID, attachment policy, appearance and usage limits. Choose **Shared resources** for workspace definitions. Choose **Hosted integrations** to create an integration or manage server keys. Use the editor to edit existing integrations. Select an agent in My agents for publication and availability reviews.

- For a description or instruction edit, check **Share instructions and description with Haiku once** before sending. This includes the selected agent’s saved draft text (or published text if no draft exists) in that request. The checkbox resets after sending. Avoid including secrets. For long rewrites that exceed the response budget, use **Open editor**.
- Try “Allow web search only on docs.example.com, up to three searches per turn” or “Allow two PDF attachments, 4 MiB each and 8 MiB total.” Check the complete new list when changing domains, origins, file types or model families. Choosing unrestricted search clears the domain filter.
- **Compare settings** reads all saved editor values directly, including instructions. It shows differences between the saved draft and the live version without sending them to Haiku or consuming a chat turn. Pending proposals and unsaved editor changes are excluded. If there is only one version, expand **All settings**.
- In documentation mode, a request such as “Change my widget title to Support” opens **My agents**. Select the intended agent, check the question and send it there.

1. Check the agent and every **From** and **To** value. These compare saved settings, including an existing draft. Unsaved form edits are invisible to Help.
2. **Decline** leaves settings alone. **Approve and save draft** writes only the reviewed edit. Typing yes cannot authorize it. A new private question replaces the review. Reviews expire after ten minutes. Ask again if the saved revision changed.
3. Reload any open editor after saving. Preview and review the full draft before publishing separately. Visitors keep the existing published version until you publish.

Haiku receives your question, up to four recent exchanges for the selected agent and selected settings including model choices, limits, origins, colors, available and assigned skill, connection and tool names, and knowledge assignment summaries where available. The comparison stays in the signed-in interface. Haiku receives saved instructions and description only when you check the sharing option. Help cannot inspect document contents, visitor chats or credentials. Avoid secrets in your questions. Private answers stay separate from visitor transcripts. **New chat** starts fresh. Sign-out, an account switch or 30 minutes of Help inactivity ends the active Help session. You can reopen saved chats after signing back in.

### Create a draft in one review

Sign in and choose **My agents → + New agent** in Blabbo Help. Try “Create a customer support agent named Support Buddy. Use Haiku, a blue launcher and the Blabbo README library.” Substitute the exact name of a Ready library in your workspace or omit the library. Help sends your question and available library names to Haiku. It does not send library contents. Library assignment requires knowledge access.

Check the name, locked model family, primary color (blue defaults to `#2563EB`) and optional preview library. Visitors cannot change the model. Other settings use editor defaults. **Approve and create draft** saves everything together. **Decline** creates nothing. If the name is in use or the library has changed, request another review. Avoid resubmitting after a lost connection until you check Agents.

**Open editor** takes you to the new disabled draft. Add instructions and preview it there. Preview can use indexed sources and future updates in the assigned library. No sources are approved for visitors, even if another agent uses them. Approve sources, publish and enable separately.

### Create and edit shared resources through Blabbo Help

In **My agents**, select **Shared resources**. You can start before creating your first agent. Ask “What skills, connections and HTTP tools do I have?” Haiku receives resource names and connection types along with your question and recent exchanges in this mode. The server keeps existing skill text, endpoint addresses, headers, credentials and execution details out of this catalog. Keep passwords, API keys and signed URLs out of chat.

**Shared edits take effect immediately.** Check the listed agents, including published versions, and any affected hosted integrations. Review the exact changes, then choose **Approve shared change** or **Decline**. If the resource or its users change before approval, ask for another review. Use **Open editor** after saving. Creating a definition leaves it unassigned. Saving does not contact an external service, discover tools, run a tool or publish an agent.

| Resource | Example request | What to check |
|---|---|---|
| Skill | “Create a skill named tone.md that tells the agent to answer in two short paragraphs.” | Check the complete Markdown. To extend it, ask “Append to tone.md that answers should include an example.” Explicitly request replacement to rewrite the entire file. |
| HTTP or MCP connection | “Create an HTTP connection named Shop at https://example.org/api with a 20 second timeout.” | Substitute a public HTTPS URL you control. Include the full URL in your request without credentials, query or fragment. New connections use no authentication. Open Connections to add credentials or headers or change a destination. |
| Connection settings | “Change the Shop connection timeout to 15 seconds.” | You can also rename a connection. Existing authentication, headers and destination stay in place. |
| HTTP tool | “Create an HTTP tool named lookup_order using Shop. GET /orders/{id} with a required string path parameter id. Use it to look up an order.” | Review the connection, method, relative path and parameter schema. Use path, query or JSON body parameters with string, integer, number or boolean values. |
| HTTP tool settings | “Update the description of lookup_order to say it finds one order by ID.” | Help can also change the display name or timeout. Edit the destination, method, parameters and advanced execution options in HTTP tools. |

To change one agent’s behavior without affecting other users of a resource, create a separate definition and assign it to that agent’s draft. Removing an assignment and deleting a definition are separate operations. Use the workspace editor for deletion.

### Test connections and discover MCP tools in Help

In **My agents → Shared resources**, use the saved connection name. Ask for one operation at a time.

- “Test the Shop connection.” **Approve test** sends an HTTP GET to the saved base URL. Reachable means the server responded. Check the HTTP status code before assuming an API route works.
- “Test the Orders MCP connection.” **Approve test** initializes MCP and lists tools to verify connectivity. It updates status and leaves the stored tool catalog unchanged.
- “Discover MCP tools for Orders.” **Approve discovery** initializes MCP, lists tools and refreshes the saved catalog. Review up to 20 names and description excerpts in Help. Use **Open editor** for the full list and schemas. Check changed tools before allowing them again.

Check the destination, authentication, headers and timeout before approving. Saved credentials and headers go to the destination when configured. Help never needs you to paste them. Decline to cancel. A new question replaces the pending review. Reviews expire after ten minutes. If connection settings change, request a new review. Neither operation invokes or assigns any tool. Treat tool descriptions as untrusted server text.

If the test fails, check the HTTPS address and credentials in **Connections**. For a timeout, check the service and timeout setting. If the result is uncertain, check the last test status before requesting another test.

Select the agent in **My agents** and ask “Which tools would help with order lookups?” Help can suggest available tools by name. Verify what they do in Connections. Ask “Check my settings before publishing” for a local review of working settings, knowledge and tool permissions. Preview the agent before publishing separately.

### Assign skills and tools through Blabbo Help

In **My agents**, choose the agent you want to change. Ask “Which skills and tools are available?” Then use an exact name from your workspace. For example, try one request at a time.

- “Assign the Tone skill.” Help appends the skill to the draft’s instructions. Removing a skill keeps the other skills in order.
- “Assign the lookup HTTP tool.” New tool assignments are enabled and require confirmation before use.
- “Assign the find MCP tool from Orders.” Discover tools in Shared resources or Connections first. Help attaches the connection if needed and selects only the requested tool. Use the editor for disabled connections or alias conflicts.
- “Remove the find MCP tool from Orders.” Removing the last selected tool detaches that connection. “Remove the Orders MCP connection” detaches all its tools from this draft.

Check the agent, resource, connection and access change on the review card. Declining makes no change. Approval updates the private draft only. Preview can use assigned tools and may contact external services after confirmation. Saving the assignment itself runs no tools. Removing an assignment preserves its shared definition. Published agents keep their current access until you publish again. If the catalog or agent changed, request a new review. Review changed MCP schemas in the editor.

### Publish, enable, disable or delete through Blabbo Help

Sign in, open **My agents** and select the agent by name. Save any open edits and preview the draft first. Request one action at a time. Check the agent name, status, allowed sites, hosted integrations, tools and approved knowledge sources on the review card. Only the approval button applies the change. Typing “yes” in Help does not approve a review.

- **“Publish this draft.”** Check the saved settings and assignment changes. The first publication shows the initial settings. **Approve publication** promotes the entire saved draft, including its visitor approvals. An enabled agent starts serving the new version immediately. A disabled agent stays disabled. Publication does not enable an agent.
- **“Enable this agent.”** **Approve enabling** makes the published version available to permitted websites and enabled hosted integrations. It does not publish pending draft edits. Check your provider key, origins and usage limits before enabling.
- **“Disable this agent.”** **Approve disabling** stops new visitor and hosted requests. The published version, private draft, integrations and keys remain saved. Re-enabling is a separate decision. Revoke unwanted server keys separately.
- **“Delete this agent.”** Disable an enabled agent first in a separate review. An unpublished draft can be deleted directly. Check the name, versions, assignments, sessions and hosted integrations. Type the exact displayed agent name in the review and choose **Approve deletion**. This removes the agent and its draft from the dashboard, detaches knowledge and revokes visitor and preview sessions. There is no undo in Help. Shared libraries, skills, tools, connections, stored history and hosted integration records remain. Revoke hosted keys separately before deleting if you want to retire them.

**Decline** cancels the proposed action. Ask again if the ten-minute review expires or settings or access change. A new question replaces the pending review. If publication fails, check source approvals, processing status and tool assignments in the editor. Reload any open editor after approval. The platform’s own Blabbo Help agent is protected from these actions.

### Add knowledge through Blabbo Help

Sign in to an account with early access to Knowledge. Open **My agents** and select the intended agent. Each request gets its own review. You can decline any step without undoing previously approved steps.

1. Ask “Add https://example.com/guide to a new knowledge library named Product guide.” Substitute a real public HTTPS page you have permission to index. Check the library and full page address. **Approve and index page** authorizes Bedrock indexing and possible charges. Only that page is queued. It starts private. This creates a workspace resource, even if you later discard the agent draft.
2. Ask “Assign Product guide to this agent.” Check the library and select **Approve and save draft**. This gives private preview access to the library, including later indexed sources. No visitor access is added. Check **Knowledge** for indexing progress. Wait for **Ready** and test the source in Preview.
3. Ask “Prepare visitor approval for the example.com source in Product guide.” Check the exact source, crawl scope and indexing time. **Approve and save draft** approves the indexed version for this agent’s draft. No other agent gets approval.
4. Review the full draft and publish separately when ready. Visitors need an enabled, published agent. Approving a source alone never publishes.

Use **Knowledge** for file uploads, pasted text, direct document imports, broader crawls, replacement and removal. Help can assign libraries containing these sources and propose approval for an indexed source by name. If names are ambiguous, use the editor to review the impact. Adding a page keeps existing approvals and the new page starts private. Automatic Help manual libraries are reserved. If a page, draft or library changes during review, request a fresh proposal.

**Can I switch Blabbo Help to Opus?** The Blabbo Help widget uses only Haiku. The instructions above for visitor model choice apply to agents that you own and configure.

## Create and secure your account

**Email and password.** Open **Sign in → Create an account**. Enter your email address and choose **Send verification email**. Open the email and follow its link. If prompted, enter and confirm your new password of at least 15 characters, then choose **Save password**. Return to **Sign in** and enter the verified email and password. A Gmail address can be used for email and password sign-in. Blabbo verifies mailbox ownership before activating password sign-in. The show/hide button beside a password field only changes how that field displays on your screen.

**Continue with Google.** Pick the intended Google account. Blabbo can accept a verified Gmail address from Google directly. Depending on the address and account state, Blabbo may ask you to verify the mailbox by email. Google sign-in can work without setting a Blabbo password. Blabbo does not request Gmail, Drive or contacts access.

**Use both methods with one account.** If you already have a Blabbo password and Google returns the same address, **Connect Google** may ask for your current Blabbo password before linking. Select **Confirm and connect** to complete the link. If you started with Google and want to add a password, sign in, open **Security → Add password**, and complete the requested Google verification and password setup. Check **Security** for **Google** and **Password** status. Linking proves control of the existing account. Typing the same email address by itself does not grant access or combine workspaces. If you signed in with a different Google account, sign out and select the original account. Treat plus aliases and other email spellings as distinct sign-in addresses.

**Recover a password.** Choose **Forgot password?** from **Sign in** or **Reset password** in **Security**. Enter your existing email address and select **Send instructions**. The page deliberately gives a generic response. Follow the newest link from your inbox, set a new password, then sign in. If your account uses Google only, continue with Google and use **Add password** if you want a second sign-in method. For an expired or already used link, start again. Check spelling, spam and inbox filters before requesting repeated messages. Sign out when leaving a shared computer. Keep passwords, recovery URLs and API keys out of chats and public issues.

## Manage personal API keys

Use [Settings → Personal API keys](https://blabbo.dev/Settings/ApiKeys) for server-side automation of your Blabbo account. Blabbo Help works without a personal key. Anthropic keys pay for model calls. Hosted integration keys connect a backend to a specific hosted integration. Keep all three kinds of credentials separate.

1. Sign in again if prompted. Key creation requires a sign-in within the last ten minutes.
2. Enter a descriptive name for the application. Choose an expiration of 7, 30, 90 or 365 days, or no expiration. The default is 30 days. Every key has full access to all management operations, including publishing and deleting agents, reading transcripts, issuing hosted keys and changing the provider credential. There are no restricted scopes.
3. Choose **Create API key**. In the one-time dialog use **Show key** or **Copy key**, save it in a secret manager, and use **Test key** to check authentication. **Done**, Escape, reloading or leaving the page permanently dismisses the secret. The list shows only the last six characters, status and UTC timestamps.
4. If you lose a key, create its replacement, update your server, test it and choose **Revoke** beside the old key. Revoke a suspected leak immediately. Revocation stops subsequent requests using that key. It leaves other keys active.

To manage agents from a trusted MCP client, choose **Streamable HTTP**, set the URL to https://blabbo.dev/mcp and configure the personal key as a bearer token through the client's secret store. Require confirmation for writes. The key grants full management access. Blabbo Help and visitor widgets do not inherit this access.

While the key is visible, expand **Test MCP publishing** and choose **Run MCP test**. Keep the dialog open until cleanup finishes. This creates a disabled agent, finds it in the list, edits a private draft, publishes it and removes it. If cleanup fails, find the named test agent in Agents and delete it. See the [MCP guide](https://github.com/max-szczurek/blabbo/blob/main/docs/management-mcp.md) for client instructions and errors.

Send the key only through an HTTPS Authorization header using the Bearer scheme. Never put it in a URL, chat, browser application, widget, screenshot or repository. Personal keys can create, edit, publish, duplicate, enable, disable and delete agents. GET /api/v1/auth/check returns 204 for a valid key and 401 for a rejected key. GET /api/v1/agents lists your agents. Append /{id} for selected settings and /{id}/changes for differences in those settings. See the [management reference](https://github.com/max-szczurek/blabbo/blob/main/docs/management.md) for examples and coverage.

### Create a hosted integration and manage its keys in Blabbo Help

Sign in and choose **My agents → Hosted integrations**. No personal API key is needed. Help sends Haiku your question, agent names and statuses, integration names, history modes, enabled states and active key labels. Keep credentials out of messages and names. Blabbo Help itself is excluded.

1. Ask “Create a disabled hosted integration named Portal for the Support Buddy agent. My host application will store history.” Choose **Host** if your application supplies history or **Blabbo** for Blabbo-managed history. The agent and history choice are permanent. Check the agent, status and history, then choose **Approve creation**. The default is disabled. No server key, MCP tools or page context are added. Only the integration is created.
2. Ask “Issue a hosted key named Backend for Portal.” Review the integration and label, then choose **Approve key issuance**. In the separate one-time dialog, use **Copy** to store the key in your backend secret store. **Show** reveals the masked value. **Done** dismisses it permanently. Help cannot retrieve it again. If you lose the value, revoke the key and issue a new one.
3. Use **Open integration** to configure MCP, page context or enablement. Publish and enable the agent separately. Each server key grants access to the integration across workspaces. Keep it off the client and derive user and workspace IDs from your authenticated backend.
4. Ask “Revoke the hosted key named Backend for Portal.” Verify the label and issuance date. **Approve revocation** permanently invalidates that key for subsequent requests. Rotate a key in use by switching your backend to a new one first.

Each change requires its own button click. **Decline** cancels it. A new question replaces a pending review. If the review expires after ten minutes or settings or keys change, request a fresh review. For duplicate names, select the exact integration or key in the editor. If an issuance response is interrupted, check **Hosted integrations → Server keys** before retrying.

### Issue and rotate hosted keys through the API

Use a personal key to [manage hosted integrations](https://github.com/max-szczurek/blabbo/blob/main/docs/management.md#manage-hosted-integrations). Create the integration for a published, enabled agent. Choose Host for application-managed history or Blabbo for stored conversations. Read the integration ETag before each key change. Save a newly issued hosted secret immediately. It appears only in the first successful response. If you lose it, revoke the key and issue another.

To rotate without downtime, issue a replacement, switch the trusted backend to it, check a hosted request, then revoke the old key. Confirm that the old key returns 401 and the new one still works. Personal and hosted keys are revoked separately.

For an isolated check, choose **Test hosted key rotation → Run hosted test** in the personal key dialog. The test creates a temporary agent and integration, uses one Haiku turn, verifies rotation and removes the test resources. Keep the dialog open through cleanup. If interrupted, disable the matching Hosted check integration, revoke its keys and disable the temporary agent. Revoke the temporary personal key when finished.

### Manage skills and tools with a personal key

Use the [management reference](https://github.com/max-szczurek/blabbo/blob/main/docs/management.md#manage-skills-and-tools) to upload a Markdown skill, configure connections, discover MCP tools and test HTTP requests. Changes to shared definitions can affect live agents immediately. To stage a change, create a new definition, update the agent’s draft assignments, then review and publish. To detach one tool, keep the remaining assignments and publish again. Other agents can continue using that tool.

For an end-to-end check, choose **Test skill and tool access** in the one-time key dialog and select **Run tool test**. The test uses your Anthropic account and a sample ticket in Blabbo’s public GitHub repository. It publishes a temporary Haiku agent, checks a skill and a read-only HTTP call, removes the tool, republishes and checks the execution count. Leave the dialog open through cleanup. If interrupted, remove the matching test agent, tool, connection and skill in that order. Revoke any temporary key.

### Manage knowledge with a personal key

Accounts with early access can manage libraries, add or replace sources, and select exact source revisions for each agent. In the [management reference](management.md#manage-knowledge), follow the library update, draft and publication steps in order. Owner search can return private information. Never forward its results to visitors.

To try this with sample data, open **Test visitor approvals** when creating a key and choose **Run approval test**. Leave the dialog open through cleanup. This uses real indexing, retrieval and model capacity. It creates two documents, publishes a temporary agent with access to one, checks both questions as anonymous visitors and removes the temporary resources. If interrupted, disable and delete the matching Approval check agent and remove its library. Revoke the key when finished.

### Update and publish an agent through the API

Read GET /api/v1/agents/{id} and save its quoted ETag. Send PATCH /api/v1/agents/{id}/draft with just the settings you want to change. Include the ETag in If-Match and a new UUID in Idempotency-Key. Review the private draft and all pending assignments. Publish the entire draft with POST /api/v1/agents/{id}/publish using the saved draft’s ETag and another new UUID. Publishing preserves the current enabled or disabled state. On a 412 error, reload and resolve competing edits. After a lost response, retry the identical request with its original UUID. The [management reference](https://github.com/max-szczurek/blabbo/blob/main/docs/management.md) includes a complete example.

For a practice run, choose **Test draft publishing → Run publish test** while creating a personal key. Keep the dialog open. Blabbo creates a temporary disabled agent, checks draft isolation, rejects a stale publish, publishes the reviewed title, then removes the test agent. If cleanup fails, the dialog identifies the agent to check in **Agents**.

## Set up your Anthropic key

Open **Settings → Anthropic API key**. Paste a working Anthropic API key and choose **Verify and save**. The key is used to discover the models available to your Anthropic account and to run your agents. Store it in the key field and keep it out of system prompts, knowledge, skills, embed code and frontend JavaScript. A Claude chat subscription and an Anthropic API key are separate. Check your Anthropic API account for quota, billing and permission issues.

The **Models** section shows available models and their capabilities. Select **Refresh models** after changing access or when an available model is missing. If verification fails, resolve the provider error before publishing. When rotating, verify the new key in **Settings** and run Preview and a live test before revoking the old key. **Remove key** disconnects the account credential and can interrupt every agent owned by the account. Specify spending controls in Anthropic and turn limits in each agent. A valid key is also shown as a prerequisite on the agent's **Embed** page.

## Create, preview and publish an agent

1. Open **Agents → New agent**. Set **Name** (up to 200 characters) and an optional **Description** (up to 1,000 characters). Use the name and description to identify the agent in your workspace. Configure the visible chat title separately in **Appearance**.
2. Enter a **System prompt** in **Instructions**, pick a **Default model family** and choose **Save draft**. For a first test, use a narrow task and include instructions for unclear or unsupported requests.
3. Open **Show preview** in the editor or **Preview** on the dashboard. Test the saved draft, then use **New chat** to test from a clean conversation. Preview is private. It can include unapproved knowledge, so use a signed-out browser to test what visitors can actually use.
4. Open **Review and publish → Publish draft**. Publishing applies the saved settings and assignments. Check **Live with changes** for pending work. Save your form edits before publishing. Tools, skills and knowledge have their own draft save buttons.
5. From the dashboard's **More actions** menu, choose **Enable** if visitor access is disabled. Publishing and enabling are separate controls. For a widget, use **Embed** to copy its script and confirm the allowed origins and API key checklist.

**Draft** indicates a private working version. **Live** indicates enabled published settings. **Live with changes** means visitors still use the published settings while you edit a draft. **Disabled** pauses visitor access. If you have a published revision and want to abandon a draft, use **Discard private changes → Discard draft**. If the editor reports a concurrent edit, reload, compare the saved values and reapply your changes. Preview uses saved changes in the Blabbo workspace. Close other editor tabs when reconciling changes.

Use **Cards** or **List** to browse the dashboard. **Duplicate** makes an independent agent for testing or a new deployment. Review its shared assignments, approvals, model, credentials and origins before publishing it. Visitor knowledge approvals are per agent and must be granted separately. **Disable** pauses access without deleting your configuration. **Delete** is permanent, so confirm the selected agent and check its widget, hosted callers and history before deleting.

## Configure models and web search

Open **Agents → Edit → Model**. **Default model family** defaults to Sonnet. Haiku typically favors lower latency, Sonnet balances speed and capability, and Opus targets more demanding work. Blabbo selects available models from the account's catalog. In that family Blabbo prefers an active model and can use a deprecated model that is still available. The normal resolver can fall back across families when the preferred one is unavailable.

| Model options control | How to use it |
| --- | --- |
| **Pin to a specific model id (optional)** | Enter the exact provider model ID when you need a specific version. Leave blank to follow the available family. A missing or retired pin falls back to family resolution. |
| **Use only the default model family** | Off by default. Turn it on to prevent all cross-family fallback. Clear the model pin and turn off visitor model selection. If the default family is unavailable, chat reports that it is temporarily unavailable. |
| **Let visitors choose a model** | Off by default. Turn it on to show the widget picker. Under **Allowed families** choose which options visitors may request. Hiding the picker still allows the normal server fallback. |
| **Max output tokens** | Default 4,096. The editor accepts 256–128,000 and the current model's supported maximum also applies. Knowledge answers have a tighter runtime cap. Lower this for short, bounded answers. |

Save the draft, test and publish after changing model settings. If a visitor reports a different model, check the published selector, default, pin and catalog availability. Check provider usage and model capability before setting a higher-cost default.

Open **Advanced settings → Web search** for public web lookup. **Let the assistant search the web and cite sources** is off by default. Use **Max searches per reply** to set 1–20 searches (default 5). Under **Sites** choose **Any site**, **Only these domains**, or **Any site except these domains**. List domains such as `docs.example.com` one per line without a path. Use **Test web search with my key** to check access, then test a real question in Preview. Anthropic bills web search as well as model usage. A model without reported web search capability skips this feature. Indexed Knowledge is configured separately and answers from selected library passages.

## Write instructions and use skills

The **System prompt** sets the agent's purpose, tone and task boundaries. It accepts up to 20,000 characters. Write instructions for what to do when information is missing. For example, “Give numbered setup steps with the exact screen labels. Ask which integration they use if the answer depends on it.” Put frequently reused instructions in **Skills** and reference material in **Knowledge**. Tool definitions belong in **Connections**, **HTTP Tools** or a hosted integration.

Open **Skills → Upload** to add UTF-8 Markdown instruction files (up to 64 KiB each and 100 files per account). Use a descriptive name, write a compact set of rules and review the content as part of your agent prompt. In **Edit → Skills (instruction files)**, choose the files, review order and the character count, and select **Save skills to draft**. A single agent can assign up to 20 skill files. Skill text is limited to 120,000 characters, and the combined limit for system prompt and skills is 150,000 characters. Test and publish the assignment.

Skills are shared workspace resources. Editing a shared file can change agents that already reference it. Read the impact notice, review affected agents, and use a separate file when you need a change confined to one agent. Check those references before deleting a skill. Keep confidential information and third-party instructions out of skills used by a public agent.

## Add knowledge without leaving the agent editor

1. Save a new agent first. Open **Agents → Edit → Knowledge → + Add knowledge**. Select an existing library or enter a name and click **Create library**. A new library is selected for you. Creating a library and adding sources save workspace resources immediately, even if you discard the agent draft later.
2. Choose **Upload documents**, **Public document link**, **Paste text** or **Website**. Select one or more files, enter a public HTTPS address or paste titled text. For a website, review the crawl scope. Confirm permission to index the content and click **Add to library**. If an upload batch stops, check the list before retrying the remaining files.
3. Watch the ready count in the editor. Processing starts automatically. Private preview can pause while the library updates. If it fails, read the error and use **Retry processing** after the cooldown. Use **Manage libraries** for replacements, incomplete uploads, withdrawals or removal.
4. Check the library for private preview. Check **Allow visitors to use** only beside ready sources that visitors should see. Checking a source selects its library. New sources start private. Adding a source from the editor preserves existing source approvals. Unchecking a library clears its selections for this draft.
5. Choose **Save and preview** to save the knowledge draft and open a fresh private chat alongside the editor. Ask a question covered by your file and check the citation. Preview searches all ready sources in selected libraries, including those kept private. To test visitor permissions, publish separately and test the enabled agent signed out. **Save knowledge to draft** saves without opening chat. Neither button publishes or enables an agent.

## Build a knowledge library

**Knowledge** is available to accounts with early access. If the navigation item is missing, first check the signed-in account. Ask the operator about availability. Agent configuration and chat work without early access. Early access allows up to three libraries per account and five sources per library, subject to deployment capacity. A library can serve multiple agents within the owning workspace. Keep sources with different audiences in separate libraries when practical. A source starts as **Private**.

| Source | Setup | Limits and behavior |
| --- | --- | --- |
| Website | **Create a library from a website** or **Add website**. Supply a public HTTPS documentation URL and confirm permission to index it. | **This page only** indexes the seed. **This page and its section** allows pages in the seed section. **Whole site on this host** starts at the home page. Section and whole-site scopes follow up to two levels and eight links per page. Robots rules and host/path checks apply. Some deployments restrict approved hosts. |
| Upload | Choose **Create an empty library**, or open an existing library and choose **Upload document**. Use an appropriate, descriptive filename. | Up to 10 MB. UTF-8 `.md` and `.txt` are supported. PDF, Word `.docx` and HTML require the configured scanner to report a clean file. The document store must be enabled. Upload queues indexing automatically. |
| Public document link | Open a library and choose **Import document**. Enter a direct public HTTPS URL to a supported file. | Up to 10 MB. Anonymous Azure Blob URLs can work. Blabbo rejects query strings, embedded credentials, redirects and private hosts. A signed access URL is unsuitable. Use **Refresh document link** to download a newer copy, then choose **Start processing** beside that source. |
| Pasted text | Open a library, give the source a recognizable title and choose **Save text**. | Up to 100,000 characters. Use **Replace text → Save replacement** to update it, then choose **Start processing** beside that source. Keep headings and use standalone descriptions to help retrieval. |

**Processing** means Blabbo is preparing the content for search. The editor and document uploads start processing automatically. On the standalone Knowledge page, **Update needed** means you can use **Start processing** or **Update sources**. Watch the ready count as each file finishes. A ready file can temporarily be unavailable while its library updates. **Needs attention** means you should check the error, fix the problem and choose **Retry source** or **Retry processing**. Wait five minutes between manual attempts for a source. **Ready** means indexing succeeded. Visitor approval is separate.

Use **Find passages** on the library to test retrieval as an assigned agent. Ask about a specific heading, a distinctive term and a task expressed in everyday words. If the answer would need instructions scattered across several sections, write a short end-to-end procedure in the document. Clean up irrelevant pages and use narrower crawl scope when appropriate. Blabbo also applies search limits, including a daily per-library limit and a deployment-wide limit. A limit or provider outage can temporarily make answers unavailable even when the library is Ready.

**New document version.** Open the source, choose **Upload replacement**, wait for **Ready**, then approve that version in each agent draft and publish. The old version's visitor approval is withdrawn when the upload is accepted. Other approved sources in the same library stay available during indexing, including a failed replacement and retry. After the replacement becomes Ready it remains private to Preview until the appropriate approval is published.

**Change one source.** New sources start private. Replacing pasted text, refreshing a public document link or recrawling a website retires the previous approval for that source across agents. Wait for **Ready**, review the content, approve the new version in each intended agent and publish. Unchanged sources keep their approvals. Use **Update source** beside one website to recrawl only that site. A full library update temporarily pauses answers from the library and requires fresh approval for every website it recrawls.

### Remove content or stop sharing it

On **Knowledge**, expand the relevant action and check the agent names before confirming. A published agent can still use a library after you detach it from the draft.

- **Withdraw visitor access everywhere** stops all agents from sharing this source immediately. It stays in the library for private preview. To stop sharing on just one agent, clear its checkbox in the editor and publish.
- **Remove document** or **Remove website** takes one source out of preview and visitor answers for every assigned agent. The review identifies which agents have approved it. Other sources keep their approvals. Document removal continues in the background. Wait for the entry to disappear. If removal fails, follow the retry prompt.
- **Delete library** removes all its sources and assignments. Wait for the library to disappear. Deletion cannot be undone.

Removal does not delete the original website or public link, or erase answers already delivered to a visitor or stored by their host.


## Approve knowledge and publish it

**How do I make an uploaded document available to visitors?** Wait for **Ready**, then open **Agents → Edit → Knowledge** and select the library. Check **Allow visitors to use** beside the document, select **Save knowledge to draft**, review the draft and choose **Publish draft**. Enable the agent separately if needed. Ready means indexing finished. The file stays private until you approve and publish that version for this agent. Replacing the document requires fresh approval and publication.

1. Use **+ Add knowledge** in the agent editor and wait for **Ready**. You can approve it directly in the agent editor. There is no separate library permission to turn on.
2. Open **Agents → Edit → Knowledge**. Select the library. Check **Allow visitors to use** for each ready source you intend this agent to cite. Use **Save knowledge to draft**. The **Assigned agents** controls in the library can also assign or detach a library in the draft.
3. Choose **Require an assigned source for answers** for a documentation-only agent. If there is no evidence or retrieval is unavailable, it can return a fallback instead of answering from general model knowledge. Test both a known question and one the manual cannot support. In preview, include the subject in each question.
4. Use **Show preview** to check answers and expand **Knowledge sources**. Uploaded and pasted text citations display a source title and excerpt without a private storage link. Website and public document link citations can link to the original public URL.
5. Check **Draft** and **Visitors** beside each source. **Private** means the saved draft has no approval for this version. **Review required** means an approval is stale. **Approved** means the version is selected for this agent. **Off** means this source is unavailable to visitors. **Published · agent disabled** means publication is complete but the agent is disabled. **Live** means this enabled agent can use the published source, subject to channel restrictions.
6. Review the entire draft and select **Publish draft**. Enable separately if needed. Test signed out. Clearing an approval in a draft leaves the published copy available until you publish the removal. To stop sharing immediately across all agents, use **Withdraw visitor access everywhere** in **Knowledge**.

**Can I approve just one file?** Yes. In Blabbo Help, choose **My agents**, select the agent and ask “Approve harbor-guide.md in Harbor Guides for visitors.” Review the agent, library, source, version and draft impact before you approve. Other sources stay unchanged. If the source or settings change, request a fresh review. For automation use `PATCH /api/v1/agents/{id}/knowledge` or the MCP tool `set_source_approval` with the reviewed version. Both save only the draft. A full PUT or `update_knowledge` replaces the entire selection.

**Revising an answer.** After a documented answer, try “Shorter”, “In twice as many words”, “Translate to Spanish” or “As bullet points”. You can chain requests without repeating the topic. Blabbo checks the current sources and generates fresh citations. Lengths are approximate. If access has changed, ask the original question again.

**Follow-up questions.** Published agents can use recent questions, preferences and earlier replies to interpret follow-ups. You can ask about a policy and then return to a previous choice. Blabbo checks that the documentation behind an earlier answer is still available before using it again. After a cited list, try “Can you explain the second option?” Blabbo uses the item name to search currently approved documentation again. This works best with a single list of 2–10 distinct, short labels and English follow-ups. If the list is unclear, access changes or the reference expires after 30 minutes, include the item name. Hosts that store history themselves can preserve conversation context using the [hosted integration guide](hosted-integrations.md#follow-up-on-a-list-in-a-knowledge-answer).

| State | Owner Preview | Published widget and hosted visitors |
| --- | --- | --- |
| Assigned and Ready, no published approval | Can retrieve | Excluded |
| Approval removed in draft only | Can retrieve while assigned | Published approval still applies |
| Approved in a saved draft | Can retrieve | New approval waits for publication |
| Current version approved and published | Can retrieve | Can retrieve if the agent and source are available |
| Previously approved upload replaced | Can test the new file when Ready | Replaced file unavailable until newly approved and published. Unchanged approved files stay available. |
| Unassigned or deleted | Excluded from the affected assignment | Excluded once withdrawal is effective |

To stop one agent from citing the source, uncheck its approval and publish. To stop visitor use across agents, choose **Withdraw visitor access everywhere** on the source in **Knowledge**. Only approve content you are comfortable sharing with anyone who can use the agent. Visitor approvals are checked against the published agent and the specific source version. The visitor cannot expand access by supplying a different library identifier. Review updated approvals for every agent sharing the library. Withdrawal or changes to the active version can hide older answers in managed history. Previously displayed messages and copies stored by a host can still contain the old excerpts.

## Connect MCP servers and HTTP APIs

A **connection** stores an endpoint and its authentication. MCP (Model Context Protocol) lets a server advertise callable tools and their schemas. An HTTP API connection provides a base URL for tools you define in **HTTP Tools**. Creating either connection does not grant an agent permission to use it.

1. Open **Connections → New connection** and choose **Kind**. Use **MCP server** for discovery or **HTTP API** for a tool builder. After creation, the kind is fixed. The GitHub read-only template is a shortcut for a supported MCP setup. Use credentials with the narrowest scope you need.
2. Enter a recognizable **Name** and your public **MCP server URL** or **API base URL**. The endpoint must satisfy Blabbo's outbound destination rules. Use HTTPS. Private or self-referencing destinations are blocked. For HTTP tools use the shared root, such as `https://api.example.com`, and add the route in the tool builder.
3. Choose **Authentication → None** or **Bearer token**. Paste the token in the write-only field. Leaving an existing token field blank keeps it. Put optional non-secret metadata in **Extra headers**, one `X-Name: value` per line. Choose **Timeout seconds** in the 5–60 range (default 30). Press **Save**.
4. Use **Test** to verify the connection. For MCP use **Discover tools**, then inspect each tool's name, description, annotations and input schema. After the provider changes a schema, discover again and review any changed tool before reapproving it.
5. Open the agent's **Tools** to allow widget tools or configure server-to-server access under **Hosted integrations**. Inspect the shared resource impact notice before editing credentials or deleting the connection. An endpoint or token change can affect more than one agent.

## Build an HTTP tool

1. Save an **HTTP API** connection. Open **HTTP Tools → New HTTP tool**.
2. Set **Name**, the tool identifier (up to 64 letters, digits, underscores or hyphens). The agent sees `http__name`. Add **Display name** (up to 100 characters) and **Description** (up to 2,000 characters). Explain when and why to call the tool.
3. Select **Connection** and **Method** (GET, POST, PUT, PATCH or DELETE). Use a relative **URL template**, for example `/v1/orders/{orderId}`. Add a required path parameter named `orderId`. The tool's destination comes from the connection.
4. Under **Parameters**, set **Name**, **Where**, **Type**, **Required**, **Description** and optional **Allowed values**. The builder accepts string, integer, number and boolean inputs. Path parameters are always required. Use query parameters for search filters. For a JSON body field, set its **Body path**, such as `customer.name`. Use **Static query** for fixed non-secret `name=value` pairs. Explain allowed input values where they affect the result.
5. Under **Response fields to keep**, list only fields the model needs, such as `items[*].sku`, one path per line. Blank keeps the response. **Include the HTTP status in the result** can help the agent interpret backend outcomes. Set **Timeout seconds** (1–60, default 20) and **Max response bytes** (1,024–1,048,576, default 262,144) to suit the endpoint.
6. Choose **Save**. If the builder cannot express your input schema and execution configuration, use **Advanced JSON → Save advanced JSON** after saving the tool's identifying fields. Both editors update the same tool. Use **Test → Run** with representative JSON input. Testing calls the actual endpoint. Use a fixture or read-only method while testing.
7. Assign the tool under the agent's **Tools**, save the draft, preview and publish. Consider the effect of editing or deleting a shared tool on already assigned agents.

## Choose tools for an embedded agent

Open **Agents → Edit → Tools**. For a discovered MCP connection, check **Use this connection** and **Enabled**, supply an **Alias**, and select **Allow** only for the desired tools. Aliases use up to 24 lowercase letters, digits or underscores. The exposed name is `alias__tool`. A tool marked **Changed since approved** needs review and another saved approval. A tool that is no longer present may need to be removed or replaced.

For custom HTTP tools, find the **HTTP tools** table, select **Use** and **Enabled**, and verify the **Requires confirmation** column. For MCP, tools that change data or lack a read-only declaration require confirmation by default. For HTTP tools, methods other than GET require confirmation by default. Review the actual behavior before changing that policy. A visitor sees an approval card before a tool requiring confirmation runs. If the visitor denies the request the pending operation is skipped. Never make a public tool depend on the widget origin for authorization. Limit the upstream credential and exposed records.

Choose **Save tools to draft**, test in **Preview** and publish. Check **Conversations** when diagnosing a call. A public widget uses the configured connection identity. For personalized or sensitive data, use a hosted integration with trusted server authentication and per-request authorization. Widget tool permissions and hosted tool permissions are configured separately.

## Embed chat on a website

1. Open **Agents → Edit → Embed & security**. Add one exact source website origin per line, up to 20. For example `https://example.com`, `https://www.example.com` and `https://example.com:8443` are three different origins. Enter the scheme, hostname and nondefault port. Omit paths, wildcards, query strings and fragments. HTTPS is required for public websites. HTTP is allowed for localhost and loopback, for example `http://localhost:3000`.
2. Configure **Appearance** and any attachments or limits. Save the draft, publish and enable the agent. Open **Embed** from the editor or dashboard. Use the checklist to confirm origin, key and status.
3. Copy **Docked chat** and place the script before the closing `</body>` tag on the allowed page. This example uses a placeholder UUID. Copy the snippet from your agent for the real ID.

   ```html
   <script src="https://blabbo.dev/widget/v1/blabbo.js"
           data-agent-id="00000000-0000-4000-8000-000000000001" async></script>
   ```

4. To make a dedicated chat page, use the **Full-screen chat** snippet, which adds `data-mode="fullscreen"`. The docked version starts with a button and creates a chat frame on open. Test from the actual configured host.
5. Check with a fresh signed-out browser. If the launcher is missing, check agent status, script URL, agent ID and the host's Content Security Policy. The page must allow the loader script and requests to Blabbo, and allow the Blabbo iframe. If the frame is blocked, compare the scheme, host and port of the actual page with the published allowlist. A CMS preview can run on a different origin.

Both layouts make room for the beginning of each reply when you send a message. You can read or scroll back while the answer continues. Choose the **↓ Jump to latest** button to see the newest text once. The button appears again if more text arrives below the window. You can also use it to reach a pending approval or an error.

Ordinary replies appear as the agent writes. In both public widget layouts, answers based on assigned knowledge can appear one section at a time. Before showing a section, Blabbo checks its citation references and confirms that the agent still has access to every source used for the answer. Some answers appear all at once if the agent cannot provide separate citations.

While the agent is writing, the answer is provisional. Source details become available when the answer is complete. If you stop the reply, the connection breaks or a source becomes unavailable, the widget replaces the draft with a notice.

| Appearance control | Default and use |
| --- | --- |
| **Title** | “Ask us”. Set the public chat label, 1–60 characters. |
| **Primary color**, **Text on primary**, **Panel background** | Default `#4F46E5`, `#FFFFFF`, `#FFFFFF`. Use six-digit hex colors. Check contrast, links and focus visibility. |
| **Icon** | Chat by default. Also Sparkle and Help. |
| **Position** | Bottom right by default. Bottom left is available. Check for overlap with your site's controls. |
| **Width** and **Height** | Default 380 × 600 pixels. Width accepts 320–520 and height 400–800. The widget adapts to smaller viewports. |
| **Welcome message** and **Input placeholder** | “Hi! How can I help?” and “Type a message…” by default. Up to 500 and 100 characters, respectively. |

| Embed limit | Default | Range |
| --- | ---: | ---: |
| Turns per visitor per hour | 30 | 1–120 |
| Turns per IP per hour | 60 | 1–300 |
| Turns per day | 500 | 1–5,000 |
| Max message length | 4,000 characters | 100–8,000 characters |

### How do I check agent usage and response speed?

On **Agents**, open an agent’s **…** menu and choose **Analytics**. Start with visitors, then select a history mode or switch to previews, tests, continuations, regression runs, Help or all traffic. Choose 7, 30 or 90 days and select **Apply filters**. Each range includes today in UTC. The previous period covers the same number of complete days immediately before the range. At 90 days that comparison has expired.

- **Accepted turns** count reservations, including those that later failed. Retries add provider calls. Quota rejections are listed separately from other outcomes.
- **Cited answers** divides verified cited answers by completed knowledge attempts, including missing evidence and withheld answers. Clarifications, interruptions and failures are excluded. A dash means there are no eligible attempts. Citations alone cannot establish correctness.
- **First text** measures the wait for the first visible response text. **Completion** measures time through the end of the turn. Each pair shows the median and 95th percentile of available accepted-turn timings as bucket bounds. For example, a p95 of ≤2 s means at least 95% finished that stage within two seconds.
- **Today’s shared allowance** uses the current agent’s daily counter across all traffic. It can include tests and monitored turns even while you filter to visitors. Separate draft counters are excluded. Select **Review limits** to check enforcement. Recent incidents cover up to 30 days when tracking is enabled.
- **Diagnostic sample** uses up to the latest 500 retained reports across all modes and traffic in the selected period, subject to diagnostic retention. Distinct recorded conversations exclude host-managed history. The USD estimate covers only reports with supported historical Haiku pricing and complete usage. Use your provider’s statement for billing. **Inspect latest trace** opens the corresponding response in Conversations.

If collection is off, only retained measurements appear. **Partial coverage** means daily counters and measurements disagree somewhere in the displayed periods across all traffic. Refresh after ongoing requests finish. Collection can start partway through a day or miss requests during restarts. Missing data is not evidence of zero use.

### How do I collect visitor feedback?

For agents in the feedback pilot, open **Agents → … → Analytics → Visitor feedback**. Select **Turn on feedback**. This takes effect for new completed replies immediately, without publishing a draft. No agent collects feedback by default. If you cannot see this option, ask the operator whether your agent is in the pilot. Enabling feedback does not enable a disabled agent.

In the public widget, visitors choose **Helpful** or **Unhelpful**, then optionally **Add comment**. Comments are limited to 500 characters. Leave out identifying details, credentials and sensitive information. The workspace owner can read comments. Choose the other thumb to change a rating. Save a blank comment to clear it. **Remove rating** also deletes the comment. In a saved conversation, the original session can revisit a rating. Comment text is not returned in chat history. Use **Replace comment** to write a new one.

For hosted integrations, your application must show the buttons and send the rating through your backend. Both history modes use the [same feedback endpoint](https://github.com/max-szczurek/blabbo/blob/main/docs/hosted-integrations.md#visitor-feedback). Your host does not need to send any conversation text with a rating.

**Visitor feedback** covers replies from the last 30 days by reply time in UTC.

- **Eligible replies** counts issued feedback references, including unrated replies. Previews and interrupted replies are excluded. A hosted app might not display every invitation.
- **Ratings** counts the latest vote per reply. Changing a vote does not increase this count.
- **Participation** is the percentage of eligible replies with a current vote. **Positive share** is the percentage of votes marked helpful. A dash means there is no denominator yet.
- **Recent comments** shows up to 50 comments, newest reply first, with the channel and rating. Treat these as visitor input. Comments never become instructions or knowledge sources.

**Turn off feedback** stops new offers and ratings. Existing feedback expires 30 days after the original reply. Visitors with a still-valid reference and access can remove an existing vote.

### Which sources are used in answers?

Open **Agents → … → Analytics → Source performance** for an agent with knowledge access. **Visitors** covers the widget and both hosted history modes. **Private previews** covers previews and draft tests, including private documents. **Published tests** shows your tests against published settings separately from visitor traffic.

Each number counts turns. Several passages from the same source or a focused retry still count once.

- **Retrieved** means search returned a verified passage. If this number is low, check whether the document is ready, assigned and approved for the relevant audience.
- **Selected** means Blabbo chose a passage as evidence. Similar documents can compete for limited space.
- **Cited** means a verified citation to the source appeared in the answer. An answer can cite several sources. Check the actual answer before judging accuracy.

The report samples the latest 500 accessible diagnostics across all traffic within the displayed retention window. It shows only observed, current source versions. The visitor and published test views require an enabled published agent and current visitor approval. The private view uses current draft assignments or the saved agent when there is no draft. A replacement starts fresh. Matching filenames are distinguished by a short identifier. Missing rows do not prove a document went unused.

Older reports without source details, ambiguous matches and incomplete outcomes are excluded as unknown. Blabbo pauses review suggestions if the selected view includes unknowns. Otherwise **Rarely cited** means at least 20 selections spanning seven or more days and citations in fewer than 10% of those turns. Use **Manage knowledge** to investigate overlap or outdated information. The report never changes approvals, removes a source or publishes your agent.

### Which questions could my agent not answer?

Open **Agents → … → Analytics → Knowledge gaps** for an account with knowledge enabled. **Visitors** shows public widget and hosted activity. Switch to **Previews and tests** to troubleshoot your own questions separately. The page uses the latest 500 accessible diagnostic reports across modes within the retention period. The selected view can contain fewer reports. This sample can differ from the longer-term totals in Analytics.

- **No matching evidence** means the retrieval step found no usable supporting material. Check the agent’s assigned libraries, source readiness and visitor approvals before adding documentation.
- **No usable citation** means the agent could not substantiate its answer from the selected evidence. Look for missing detail or conflicting wording.
- **Clarification needed** means the agent asked for more context. Review the preceding messages before deciding whether to change a document.
- **Operational problems** include search outages, timeouts and exhausted limits. These are separate from documentation gaps. Host-managed history provides reason counts only because the host keeps the questions.

Open **Recent examples** to compare repeats. Blabbo groups matching questions within a reason and review status, ignoring case, extra whitespace and trailing question marks. Clarifications stay within the same conversation. **View sample** opens the trace. When diagnostic recording is enabled, **Compare & test** opens the test workspace. **Manage knowledge** opens the agent’s Knowledge section.

Use **Mark reviewed** after investigating or **Dismiss** for questions outside your scope. Open **Reviewed and dismissed** and select **Reopen** to return an item to the list. These actions apply to the displayed occurrences only. Future occurrences start open. Reviews expire with the underlying diagnostics and never change documents, approvals or the published agent. Blabbo reads current message text when you open the page and keeps no extra copy.

### How do I get email alerts for an agent?

Where enabled, open **Agents → … → Analytics → Email alerts**. Alerts start off for each agent. Review the verified account email shown on the page. Choose incidents such as daily turns, daily tokens, hourly usage, repeated rejections or a busy provider. Select **Save and enable alerts**. The daily token warning also needs a positive token warning budget in the agent’s published limits.

Select **Send test email** to check delivery. You can request one test per agent every 15 minutes. Refresh the page to check recent activity. **Accepted** means SendGrid accepted the request. Check your inbox and spam folder to confirm delivery. **Queued** may include retries. **Failed** means sending failed. **Unknown** means the result was uncertain and Blabbo stopped automatic retries to avoid duplicate emails.

Blabbo normally sends one alert per incident type per hour. Increased severity can trigger a second alert. A busy provider indicates pressure, without estimating quota remaining. Emails link back to Analytics and omit chat text. Sign in as the owner to view details.

**Mute** keeps your selections. **Resume saved alerts** starts with new incidents. **Unsubscribe** removes the subscription for this agent. Changes invalidate previously queued messages, but cannot recall email already submitted. If your verified address changes, review the recipient and save again. If delivery is paused, existing subscribers can still mute or unsubscribe.

### How do daily limits work across chat modes?

In **Embed and limits**, set the warning percentage (80% by default). The optional daily token warning counts input and output tokens together. Zero turns that warning off. These warnings never stop a reply. A provider busy signal means the provider reported pressure. It cannot tell you how much provider quota remains.

The widget and both hosted history modes share the agent’s daily allowance, which resets at midnight UTC. By default all three stop accepting new questions at the limit. Select **Host stores history** or **Blabbo stores history** to allow that hosted mode to continue in monitor-only mode. Existing host-managed settings stay as configured. When enabling extra Blabbo-managed turns, choose **Save draft**, review the impact, check the confirmation and save again. With Blabbo Help, request this change on its own and review the proposal. Publish the draft to apply it. Clear the corresponding option and republish to restore enforcement.

For example, if the widget used 300 turns and your host used 200, a limit of 500 stops the widget. A hosted mode set to monitor only can still accept turn 501. Extra turns can increase charges. Use different agents for independent allowances. Hourly limits stay active on each server instance. Hosted requests use the host’s signed user identity for the per-user limit.

These limits bound visitor use. They do not guarantee how much your Anthropic account spends. A busy network can reach the per-IP limit across multiple visitors. Start conservatively and monitor real usage. Test mobile and desktop on the published page. Changes in the editor require saving and publishing before they affect visitors.

**Developer session IDs.** By default the browser keeps a visitor session. **Allow `data-session-id` in the embed code** permits your site to supply an unpredictable GUID to reopen the same chat in another browser. Anyone with the same ID can reuse the conversation. Generate the value on your backend, keep it scoped to the authenticated user and conversation, and render it only on your own authenticated pages. Omit it for anonymous public pages. An agent UUID identifies the widget and can appear in HTML. Never put a provider key or hosted server key in the snippet. An origin allowlist controls embedding and cannot grant per-visitor data permissions.

## Configure chat attachments

**Chat attachments** let a visitor send a file for a conversation. Use **Knowledge** for durable reference material you want the agent to consult across conversations. The two features have different format lists, controls and retention.

Open **Edit → Advanced settings → Chat attachments** and enable **Allow users to attach files**. Set **Allowed extensions**, **Maximum MiB per file**, **Maximum combined MiB per message**, **Maximum files per message** and **Retention in days**. Defaults are 10 MiB per file, 20 MiB combined, five files and 30 days, with attachments off. Allowed ranges are 1–10 MiB, 1–20 MiB, 1–5 files and 1–90 days. **Allow hosts to narrow the policy per page** is on by default and permits tighter limits, including disabling uploads for a turn where supported.

| File | How chat uses it |
| --- | --- |
| PDF | Sends selected document content and can cite a page. |
| JPEG, PNG, WebP, GIF | Supplies image content to the model. |
| Markdown, plain text, Word DOCX | Reads extracted text. Use the newer `.docx` format. |
| CSV, XLSX | Can select and aggregate rows and cite ranges. Excel formula results depend on saved cached values. |

Save, preview and publish the policy. Blabbo-managed attachments require private storage and malware scanning. If a file fails, try a clean, supported file inside the agent and page limits and check storage availability. For hosted history, the host can own the files and scanning, or use managed file IDs where Blabbo stores history. Match file IDs to their conversation and scope. Uploaded file references can expire or be deleted. Replies may quote text after an original expires, so handle sensitive material according to your application's policy.

## Use a hosted integration

Use hosted chat when your application owns the UI or needs per-user and per-workspace access. Your backend authenticates the user, verifies the workspace and calls Blabbo. A browser should never receive a hosted server key. [Hosted integration API reference](hosted-integrations.md)

1. Publish and enable the agent. Open **Hosted integrations → New hosted integration**.
2. Enter **Name**, choose **Agent**, and select **Store chat history in → Host application** or **Blabbo**. Agent and history owner are fixed after creation. Create a new integration when either must change.
3. Optionally choose an **MCP connection**. Select **MCP authentication → Use the connection’s authentication** or **Host supplies a bearer token each turn**. Set **MCP workspace argument** to the exact tool schema field for the workspace, such as `organization`. Blabbo binds that field to the trusted workspace ID and omits tools that don't declare it.
4. Under **Allowed MCP tools**, list exact tool names, one per line. Read-only names are plain, for example `get_order`. An entry such as `write:receive_order` gives standing approval for a write. Hosted turns do not show the widget's approval card. If a user must confirm, enforce that in the host before allowing the write.
5. Select **Enabled**, decide whether to **Accept page context**, and **Save integration**. On **Server keys**, enter a label and **Create key**, then copy the secret once into a backend secret store. To rotate, create a second key, update your host, test, then **Revoke** the old key.

Send `Authorization: Bearer <integration key>`, `X-Blabbo-User: <user UUID>` and `X-Blabbo-Workspace: <workspace UUID>` on backend requests. For per-turn MCP authentication on a turn, send the raw token in `X-Blabbo-Mcp-Token`. Derive scope values from authenticated server state. Verify resource access in the host and the tool service. The integration key authenticates your backend.

| History owner | Request pattern |
| --- | --- |
| **Host application** | `POST /api/hosted-integrations/v1/{integrationId}/turns` with oldest-first `messages` containing `role` and `text`, ending with the current user. Up to 40 entries and 32,000 text characters total. Emitted answer history belongs in your application. |
| **Blabbo** | `POST /api/hosted-integrations/v1/{integrationId}/conversations`, then `POST /api/hosted-integrations/v1/{integrationId}/conversations/{conversationId}/turns` with `{"text":"What is outstanding?"}`. Use GET on the conversations collection or item to read scoped history. |

Consume `text/event-stream`. Ignore keep-alive comment lines. Treat `status` as progress, append `delta`, associate `citation` events with the reply, finalize on `done` and surface `error`. A stream ending before either terminal event is incomplete. After an interrupted write, check the actual state before retrying. Canceling a response cannot undo a completed operation.

**Restrict tools for a turn.** Send `allowedMcpTools` with exact MCP names to intersect the integration's tool allowlist with the needs of a particular request. Omitting it or passing null uses the integration defaults. An empty array disables MCP for that turn. Compute the list on the host server and preserve the intended restrictions on retries.

**Page context and files.** With **Accept page context**, a host can provide a structured snapshot of the current screen. Treat it as additional context and authorize every lookup independently. Turns with page context or attachments restrict hosted MCP access to read-only tools. The API reference gives payload fields and multipart examples. For published knowledge, both history modes use current approved source versions. A hosted read-only lookup can collect supported live facts while the documentation answer uses supplied evidence.

**Diagnose a hosted request.** Check the base URL, integration ID, enabled states, key and required UUID headers. A route for the other history mode returns 404. If a tool is missing, inspect discovery, exact names, the workspace field, per-turn allowlist, credentials and whether page context or files restrict writes. Test with at least two legitimate user and workspace scopes before production. A caller with a different scope must have its own authorized history.

## Inspect history and operate safely

Open **Agents → More actions → Conversations** (formerly Transcripts). Pick a conversation to see stored messages and **Tool executions** with the exposed tool name, status, time, duration and available input or result details. Preview conversations have a badge. Cross-check errors against the agent's published settings and tool service logs. Host-owned histories are retained by the host application. For managed history, access depends on the conversation scope. A fresh widget chat or clearing browser storage may open a new session without deleting prior server-side data.

### How turns are counted

A turn counts against the daily limit once Blabbo reserves it. If the model fails or you stop the response afterward, that reservation still counts. A rejection before reservation, such as sending another message while a response is in progress, uses no turn. A model retry or resuming a tool approval can use more tokens without consuming another turn.

For selected agents, Blabbo measures usage and timing separately for the widget, Blabbo-managed hosted history and host-managed history. Preview, owner tests, saved regression runs and Blabbo Help activity are labeled separately from visitor questions. Published tests can consume the published agent’s allowance. Draft tests use the draft’s counters. Daily limits reset at midnight UTC.

These measurements can run with response diagnostics turned off. They contain counts, outcomes and timing ranges. They exclude chat text, external user identifiers and tool contents. The daily usage counters continue to determine quota even if measurements are delayed or missing.

### Inspect response diagnostics

Open a conversation and expand **Response diagnostics** below a reply. For example, ask “Can you summarize the privacy policy?” and follow with “In twice as many words.” Check whether the second request says **Expand previous answer**, whether a prior answer was included and whether the answer cited a source. First text measures time from execution start to the first answer text or verified section, excluding admission checks and network delivery. The timeline shows elapsed time per stage. A retry can explain extra latency or token usage. Citations show evidence was used and do not guarantee correctness.

Use **Find response** with the trace ID from a report or the streaming response header `X-Blabbo-Trace-Id`. Host-managed turns show metadata only, most recent first. **Copy diagnostic report** copies execution metrics without transcript content, tool arguments, source text or user identifiers. The original conversation and tool details may contain private information. Share only the report with trusted support. Older messages, expired traces and missing reports show available message totals only. Reload if a new trace is still being saved.

### Use the recommendations

Open **Response diagnostics → What to check** below a reply. This section appears when the saved trace has something to review. The checks run as you view the report, use existing metrics and make no model calls or configuration changes. Older traces can have fewer details. The recommendations describe that turn. Links open the agent’s current settings.

- **Treated as a new topic** shows how Blabbo interpreted a message after earlier exchanges. If you meant a follow-up, open **Test knowledge**, choose **Published**, and try the original question followed by a more explicit reference. The link opens an empty form. You decide what to submit.
- **Shortened history**, **Earlier history left out** or **Earlier answer withheld** explain why context may be missing. Review the history list and current source permissions. When editing an answer, using just the latest exchange can be intentional.
- **No supporting evidence** or **No verified citation** means you should check **Knowledge** for relevant content, indexing and published approvals. A full or nearly full evidence budget (at least 95% used) is a hint to try a more specific question if an answer was incomplete. It does not establish that useful material was omitted.
- **Model retries** can explain extra wait time. The inspector reports separate retry time only for dedicated retry stages. Check **Model** for output limits and **Message limits** for usage limits. For tool errors, review **Tools** and confirm whether an action took effect before retrying.

A cited answer can still have a recommendation. The checks cannot determine factual correctness or infer which missing document would have answered a question. Copied reports still exclude protected details.

### Compare answers and save regression tests

1. Open **Agents → More actions → Conversations**, open a conversation and choose **Compare & test** beside the question you want to check. Use **Test knowledge** first if you need a conversation with sample data. Host-managed traces contain no questions to replay.
2. Select **This question** or include up to four preceding questions. For example, select **Last 2** on “In twice as many words” to include “Can you summarize the privacy policy?” Read the selected questions before proceeding. Each must fit both the 4,000-character test limit and the agent’s message limit.
3. Choose **Cited answer** for the last question. Optionally specify a phrase that must appear in the answer (case-insensitive substring) and up to ten assigned sources that must all be cited. Retrieval alone does not count. A replaced document with the same source ID can still qualify. A removed source must be reassigned or the test recreated. For an unsupported question, choose **Documentation fallback without citations** and leave the phrase and sources empty.
4. Choose **Run comparison** for a one-off check, or give the test a name and choose **Save test**. Saving does not run it. Open **Saved tests** from Conversations or the editor and run a saved test whenever you change settings. Review results before publishing. Tests never publish or block publication.
5. Compare each original reply with the new answer, citations, source count, latency, token usage and estimated cost. An original answer can be unavailable if the conversation or its approved evidence is gone. Missing metrics stay unavailable. **Passed** means the configured checks succeeded. **Failed** identifies a failed check. **Review** flags a lost cited answer or an increase over 25% in time or estimated cost relative to that original turn. These comparisons are signals from a single run. Check factual accuracy yourself.

**Before you run a comparison**, read the estimate in Help, Knowledge tests or the suite review. Opening the review makes no provider request. The model estimate uses comparable test turns with recorded usage, or recent knowledge answers on the same agent revision when available. With one priced observation it scales that amount by the turn count. With multiple observations it shows the observed low and high scaled to the run. The coverage count tells you how many turns had usable prices. Unknown charges do not count as zero.

The knowledge retrieval estimate allows one search per assigned library per turn. A follow-up may search fewer libraries. Model and search amounts use the inspector’s historical benchmark rates. These are planning estimates and exclude storage and infrastructure. **Last run** describes a previous result. **Recorded usage** after a run uses reported tokens and search attempts when available. Review again after ten minutes or if the configuration, test or estimate changes. Each approval is single-use.

Replay uses the current draft, or saved settings if there is no draft. Each run starts fresh, carries forward only answers produced during the run and requires conversation memory for multiple questions. Private preview can use private assigned material. It cannot establish visitor access. Tools, attachments and external actions are excluded. Normal provider charges, usage limits and retrieval budgets apply. If a run stops, try fewer turns or resolve the reported problem. Check the timestamp of the last completed result.

Save only sample data. Up to 100 tests per agent retain encrypted questions, expectations, source references, baseline metrics and the last completed result until you delete the test or agent. These can outlast conversation and diagnostic retention. Choose a numbered citation or expand a document under **Sources** to read its excerpt. Press Escape to return to the citation. A passing citation check confirms the agent met the test’s conditions. Check the actual supporting text yourself.

For a saved test, Blabbo keeps the latest completed run’s encrypted answers and excerpts for up to 30 days. This includes Help comparisons and saved suites. Opening the result again costs nothing. A new completed run replaces it. Changes to the configuration, source versions or assignments can hide earlier evidence. Older runs and results over the storage limit (128 KiB of serialized evidence per test) may have only metrics. A paid rerun is always a separate decision. To remove a case, open **Saved tests → Delete → Delete test**. This leaves the original conversation and configuration unchanged.

### Run several knowledge tests before publishing

For agents enrolled in the batch pilot, open **Saved tests** in the agent editor. Check individual tests and choose **Run selected**, or choose **Run all**. The next page lists the exact tests, the saved draft or saved settings they will use, total turns, remaining daily turns and estimated search capacity. Blabbo counts up to one search per assigned library per turn. A follow-up can use fewer. The cost review uses the same historical estimates as individual comparisons. **Unknown** means comparable priced usage is unavailable. Search charges appear separately. Capacity is shared, and this review reserves nothing.

1. Check the list, then choose **Confirm and run** within ten minutes. If the review exceeds a limit, choose fewer tests or wait for capacity. Each case runs in its own private conversation. Questions within a case share that case’s history. No tools run and nothing is published.
2. Return to **Saved tests** or choose **Refresh progress**. The latest suite shows the tests completed, their outcomes, and turns started for each case. Only one suite per agent can be active. **Stop after current turn** cancels queued work or stops the next turn. A started turn may still be charged.
3. Open an individual test to inspect its last completed comparison. Run it individually to see fresh replies. **Stale** means settings or sources changed, or the result predates version tracking. An edit can stop an active suite. **Interrupted** means completion could not be confirmed. Check usage before starting a new run. Blabbo never automatically repeats a possibly billed attempt.
4. Check **Review and publish** for the latest suite summary. Check which tests you included. A passing subset only covers that subset. Private preview includes private sources. Verify visitor approvals separately.

### Inspect a knowledge follow-up

Under **Agents → More actions → Conversations**, open **Test knowledge**. Choose **Published** to start an isolated test of an enabled public knowledge agent with an allowed site. Ask your opening question. On its conversation page, use **Test a follow-up** to keep the same context. For example, ask “Can you summarize the privacy policy?” and then “In twice as many words”. To compare the original question with the actual search query, check **Save the exact search wording** before running that follow-up. This is off by default and applies only to that test turn. Use synthetic questions without personal information or secrets. Wording can include earlier messages. It is encrypted and expires with the report.

Choose **Preview** to test the current draft, or saved settings when there is no draft. **Test in Preview** by a visitor question fills the test box for review. Edit the wording to remove sensitive details before submitting. Preview runs a standalone question and may search private assigned documents. Restate the topic for a short follow-up. Neither test changes an existing visitor conversation, publishes settings, calls external tools or runs agent actions. Both use model and search quotas and save their own conversation.

Expand **Response diagnostics**. The resolver interprets the request in context. The answer model can use a smaller selection, especially when editing only the previous answer. The history list shows prior questions in order where available, whether each stage received the answer, and which exchanges were clipped, withheld or excluded. A selected list item can bypass the resolver. Host-managed reports use positions without copying the conversation. Older reports may have totals only.

**Knowledge sources** compares eligible results returned by search with passages selected for the answer. A focused retry may use fewer passages. A selected source was available to the model, while a citation is a reference it actually returned. The inspector checks the current published approvals before showing protected source names. If a source changes or is withdrawn, its earlier name and dependent search wording can be hidden. Draft searches show passage totals. **Copy diagnostic report** excludes questions, source identities and search wording.

For missing citations, check that an approved, published source answers the question. For a search limit, check whether the library or site budget is exhausted. Those limits reset at midnight UTC. A provider failure or timeout calls for checking service health. For an output limit, try a narrower question or review model settings.

Operators can disable capture with `Blabbo__Diagnostics__Enabled=false` or set `Blabbo__Diagnostics__RetentionDays` from 1 to 30 (default 30). Cleanup runs hourly. Recording is best effort. With complete Haiku 5.5 usage the estimate uses historical benchmark rates per million tokens ($0.10 input, $0.50 output, $0.01 cache read and $0.125 short cache write), plus $0.001 per search attempt. Other rates, incomplete usage and long cache writes show unavailable. Infrastructure, tools and storage are excluded.

For rollout, first test the saved draft. Then publish and verify from a fresh signed-out visitor or a correctly scoped host backend. For an urgent pause, disable the agent, revoke a compromised key or choose **Withdraw visitor access everywhere** for sensitive material as appropriate. Check shared impact before editing a connection, skill or HTTP tool. Keep private data, visitor messages and credentials out of public bug reports.

Blabbo stores workspace settings and may retain conversations. It sends requests to Anthropic and configured providers as needed for the features you enable. The workspace owner should decide which materials and tools can be exposed, communicate chat handling to visitors, and minimize what tools return. The public policies explain operator access and account deletion requests. [Privacy policy](https://blabbo.dev/privacy) · [Terms](https://blabbo.dev/terms)

## Troubleshoot common problems

| Symptom | What to check |
| --- | --- |
| Password or verification email did not arrive | Verify the address and check spam. Use the newest link. A generic confirmation avoids revealing whether an account exists. If Google created the account and you need a password, start from **Security → Add password**. |
| Preview works but website chat is missing | Confirm published revision, **Enable**, current key, exact allowed origin and script installation. Check the host browser console for script, request or iframe policy failures. |
| Visitor sees old instructions | Save all relevant forms, review **Live with changes**, publish, and start a fresh chat when testing. |
| Chat chooses an unexpected family | Check the saved and published default, pin, visitor selector and **Settings → Models**. A missing model can trigger fallback unless **Use only the default model family** is enabled. |
| The model never searches the web | Enable web search, use the test button, check model capability and domain settings, then publish. |
| Document shows Update needed | Direct uploads queue automatically. For a source requiring a manual start, select **Update sources** or the source control. If progress shows failed, check the error and retry after cooldown. |
| Ready document is missing from visitors' answers | Check library assignment, current per-source approval, **Save knowledge to draft**, **Publish draft** and whether the agent is enabled. Retest signed out. |
| Previous version disappeared after replacement | Accepting a replacement revokes the old file's approval. Wait for the new file to become Ready, approve it and republish. Use **Find passages** if expected content is missing. |
| Other files disappeared after changing a public link | Check whether a full library update is running. Refreshing one link preserves other approvals. Only the new copy needs fresh approval and publication. |
| Citation displays a filename without a link | Uploads and pasted text have no public storage URL. Website and public link citations can point to the source. |
| Agent says there is no matching documentation | Search for the same term with **Find passages**. Refine the question, confirm crawl scope and inspect the indexed version. Check early access limits and provider availability if retrieval itself fails. |
| Word upload is unavailable | Use `.docx` under the upload size limit and ensure it is clean. Knowledge indexing requires scanning for DOCX. Chat attachments additionally require an enabled attachment policy and their own storage/scanning configuration. |
| Connection works but a tool is absent | **Discover tools**, allow the exact tool, review changed schemas, save and publish the correct permission scope. Hosted permissions live under the integration. |
| Tool asks for confirmation | Widget tools can require an approval card. Inspect the proposed action and arguments. Check the tool configuration if confirmation is unexpected. |
| Responses stop or return quota errors | Check the agent's per-session, per-IP and daily limits, message length, model access, provider quota and, for RAG, knowledge retrieval quota. Retry with a scoped test after the applicable limit resets. |
| A hosted answer stops during a write | Check the external system and the attempt's status before retrying. Replaying a write can repeat the effect. |

## Glossary

- **Agent** is the saved assistant configuration.
- **Draft** is the private revision you edit and use in Preview. **Published revision** governs visitor-facing behavior.
- **Connection** defines an authorized endpoint. A **tool** is an operation the model can ask the runtime to call.
- **Skill** is a reusable set of Markdown instructions. A **knowledge library** is a collection of indexed reference sources.
- **Ingestion** indexes source material for retrieval. **RAG** uses retrieved passages to ground a generated answer.
- **Visitor approval** lets one agent use one reviewed version of a source after publication. Withdrawing access everywhere invalidates this version’s approvals across agents immediately. Other sources keep their approvals.
- **Origin** is the scheme, host and optional nondefault port of the page containing a widget.
- **MCP** is Model Context Protocol. **Hosted integration** authenticates a backend that serves its own users and workspaces.
- **Attachment** is a file provided for chat. **Citation** points to the evidence an answer uses.

For self-hosting and deployment controls, see the operator guide. [Operations](operations.md)
