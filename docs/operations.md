# Running Blabbo

[Blabbo](../README.md) · [Hosted API](hosted-integrations.md)

## Run it locally

You need the .NET 10 SDK, a SQL Server or Azure SQL database you can write to, a Key Vault key, and either the development login described below or a Google OAuth client with `https://localhost:7294/signin-google` as a redirect URI.

```bash
dotnet dev-certs https --trust
az login   # lets DefaultAzureCredential reach Key Vault

cd Blabbo.Web
dotnet user-secrets set BLABBO_SQL_CONNECTION_STRING "<connection string>"
dotnet user-secrets set BLABBO_KEYVAULT_KEY_ID "https://<vault>.vault.azure.net/keys/<key-name>"
dotnet user-secrets set BLABBO_GOOGLE_CLIENT_ID "<client id>"
dotnet user-secrets set BLABBO_GOOGLE_CLIENT_SECRET "<client secret>"

dotnet run --launch-profile https
```

The app listens on `https://localhost:7294` and `http://localhost:5294`. To skip Google while testing, set `BLABBO_DEV_LOGIN_SECRET` (32 or more characters) and `BLABBO_DEV_LOGIN_EMAILS`, then open `/dev/login`. A red banner shows whenever dev sign-in is on.

Once signed in, add an Anthropic API key under **Settings**, create an agent, choose a model, and send a message in **Preview**. Verify the reply before adding tools. The preview uses the owner's Anthropic account.

## Roll out draft and publish

Migration `0016_agent_drafts` adds private draft storage and keeps existing agent IDs and enablement. Existing embeds and hosted integrations continue to read the published agent record.

Rehearse the migration on a copy of the database and check an existing embed and a hosted integration. Before releasing to a shared database, drain old console instances so no earlier version can save agent changes directly. Verify that a draft opens in preview and that a public client keeps using the published configuration until publication.

For rollback, pause console writes and keep the additive schema. Retain draft data and serve the last published configuration. Do not reopen console writes on a build that predates draft isolation.

## Tests

```bash
dotnet test Blabbo.Tests
```

Unit tests run without external services. Integration tests that use SQL run only when `BLABBO_SQL_CONNECTION_STRING` is set, and are skipped otherwise. They create throwaway `test-{guid}@blabbo.test` users and delete them afterward, but point them at a development database, not one with data you care about. The live Claude tests also need `BLABBO_CLAUDE_API_KEY` and Key Vault access, and skip when those are missing.

## Azure resources

The staging deployment uses the following services. Blob Storage is optional for text-only deployments.

| Resource | What it is used for |
|---|---|
| App Service (Linux, .NET 10) | Runs `Blabbo.Web`. Turn on HTTPS only, Always On, and a system-assigned managed identity. Set the health check path to `/health`. To make App Service wait for readiness when replacing a worker, also set `WEBSITE_WARMUP_PATH=/health` and `WEBSITE_WARMUP_STATUSES=200`. |
| Azure SQL Database | Stores accounts, agents, conversations, usage, encrypted secrets, and the ASP.NET Core Data Protection key ring. Use SQL authentication with `Encrypt=True`. |
| Key Vault | Holds an RSA key that wraps stored secrets, and optionally a second RSA key that protects the Data Protection key ring. |
| Key Vault access for the app | Give the App Service managed identity `get`, `wrapKey`, and `unwrapKey` on those keys. This can be an access policy or the Key Vault Crypto User role. |
| Google OAuth client | Provides sign-in. Add `https://<your-host>/signin-google` as an authorized redirect URI. |

Database tables are created and updated by the app at startup from the embedded scripts in `Blabbo.Core/Migrations`. The scripts are additive and idempotent, and a SQL application lock keeps two instances from migrating at once.

On Azure the app authenticates to Key Vault with its managed identity, so no Azure credentials go in app settings. Each owner supplies their Anthropic key in Settings.

## Configuration

Settings use flat names and can be supplied as environment variables, App Service application settings, or `dotnet user-secrets`. Nested settings use `:` in configuration files and `__` in environment variables.

| Setting | Required | Purpose |
|---|---|---|
| `BLABBO_SQL_CONNECTION_STRING` | Yes | Connection string for the Azure SQL database. Outside Windows it must disable integrated security, for example with `Trusted_Connection=False`, or the app refuses to start. |
| `BLABBO_KEYVAULT_KEY_ID` | For stored secrets | URL of the Key Vault key that wraps stored secrets, for example `https://<vault>.vault.azure.net/keys/<key-name>`. A versionless URL uses the current version. |
| `BLABBO_GOOGLE_CLIENT_ID` | For sign-in | Google OAuth client ID. Without it and the secret below, the sign-in page reports that Google is not configured. |
| `BLABBO_GOOGLE_CLIENT_SECRET` | For sign-in | Google OAuth client secret. |
| `BLABBO_SENDGRID_API_KEY` | For account email | SendGrid key restricted to Mail Send. Store it as a secret. |
| `BLABBO_SENDGRID_FROM_NAME` | For account email | Sender display name, such as Blabbo. |
| `BLABBO_SENDGRID_FROM_EMAIL` | For account email | Verified sender address. Authenticate the sender domain before production use. |
| `BLABBO_EMAIL_ENROLLMENT_ENABLED` | Optional | Set to `false` to pause password signup, adding passwords and linking new Google identities to existing password accounts. Existing sign-in, Google mailbox verification and password recovery continue. |
| `BLABBO_ALLOWED_EMAILS` | Outside Development | Comma-separated list of emails allowed to sign in. It is checked on every request, so removing an address locks that user out. If it is empty, everyone is denied except in the `Development` environment. |
| `BLABBO_DATAPROTECTION_KEY_ID` | No | URL of a Key Vault key that protects the Data Protection key ring at rest. The key ring is stored in SQL either way, which keeps sign-in cookies valid across restarts and instances. |
| `BLABBO_PUBLIC_BASE_URL` | Recommended | Public base URL of your deployment, used when building the embed snippet. |
| `ASPNETCORE_ENVIRONMENT` | No | `Development`, `Staging`, or `Production`. It controls dev sign-in and which credential is used for Key Vault. |
| `BLABBO_DEV_LOGIN_SECRET` | No | Enables `/dev/login`, a shared-secret sign-in for testing. It must be at least 32 characters, and it only works in `Development` and `Staging`. In `Production` the page returns 404. |
| `BLABBO_DEV_LOGIN_EMAILS` | With dev login | Comma-separated emails that dev sign-in may sign in as. |
| `Blabbo:DevLogin:Disabled` | No | Set to `true` to switch dev sign-in off without removing the secret. |
| `Blabbo:Outbound:AllowedPorts` | No | Ports that MCP and HTTP tools may call. Defaults to `443`. |
| `Blabbo:Outbound:AllowHttpForDevelopment` | No | Allow plain HTTP for outbound calls. It is honored only in `Development`. |
| `Blabbo:Outbound:SelfHosts` | No | Extra host names of this deployment that outbound calls must refuse. The App Service host name is added automatically. |
| `AZURE_CREDENTIALS_BLABBO` | No | Development only. Service principal JSON with `tenantId`, `clientId`, and `clientSecret`, used to reach Key Vault. If it is absent, the app uses `DefaultAzureCredential`, for example your `az login`. |
| `BLABBO_CLAUDE_API_KEY` | No | Used only by the live smoke tests. It is never used to answer for an agent. |

Keep real values out of the repository. Use `dotnet user-secrets` locally and application settings or Key Vault references in Azure.

## Managed attachments

Widget and Blabbo-managed hosted conversations use the private Blob container at `Blabbo__Attachments__ContainerUri`. Create the container before enabling uploads and grant the app identity only blob read, create, delete, and tag-read access to it. Enable Defender for Storage on-upload malware scanning and scan-result index tags. Uploads become readable only when the app observes a clean scan. Use a container lifecycle rule to remove orphaned blobs and handle any storage-level version or soft-delete retention. Blabbo expires draft uploads after 24 hours and purges expired or removed files in its background worker.

For host-owned history, configure storage and scanning in the host and use the [multipart turn endpoint](hosted-integrations.md#host-managed-files).

## Deployment and readiness

### Validate sign-in before rollout

Set a trusted HTTPS `BLABBO_PUBLIC_BASE_URL` and a verified SendGrid sender. Use controlled test addresses to test password-first linking, Google-first enrollment, third-party email verification, recovery and sign-out. Test expired and used links. Confirm that each pair of sign-in methods opens the same workspace.

Migration 0017 stops if existing rows share a normalized email. Review those identities and their workspace ownership before retrying. Pause enrollment if sign-in checks fail. Keep a compatible build with the secured Google callback available for rollback.

The bundled password screening list uses entries of at least 15 characters from the [NCSC common password dataset](https://github.com/danielmiessler/SecLists/blob/master/Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt). It is checked locally. The list covers common passwords from the dataset.

The [deployment workflow](../.github/workflows/main_blabbo_staging.yml) runs on pushes to `main` that touch the Web, Core, or Tests projects or the workflow itself. It also supports manual dispatch. Pull requests run the build and unit checks. The deploy job targets `main`. It runs after packaging and verifies that `/health` reports the expected Git revision. Changes to the [user manual](user-manual.md) also trigger deployment and [automatic Help rotation](blabbo-help.md#update-the-manual).

Publish with `dotnet publish Blabbo.Web -c Release` and deploy the output to the App Service, for example with the `azure/webapps-deploy` GitHub Action. Set the configuration above as application settings first.

When a legacy hosted agent and Key Vault are configured on App Service, Blabbo loads that agent's model access during startup. The health endpoint returns 503 while that warm-up is in progress. It also reports the running build revision so deployment checks can distinguish the new worker from an earlier one.

A healthy response confirms SQL connectivity and reports the build revision. Check **Preview** separately to verify model access. For a hosted integration, also run a scoped read against a known record and reopen the conversation through its history owner.

### Rename compatibility

Use the `BLABBO_` settings and `Blabbo` configuration section for new deployments. The app accepts the former `AGENTDOCK_`, `AZURE_CREDENTIALS_AGENTDOCK` and `AgentDock:` keys when the matching new setting is absent. The Azure resource group, staging App Service, SQL database and Key Vault keep their provisioned IDs.

New embeds load `/widget/v1/blabbo.js` and hosted callers use `X-Blabbo-User`, `X-Blabbo-Workspace` and `X-Blabbo-Mcp-Token`. Existing script URLs and headers are accepted during migration. The widget's v1 browser messages and storage keys retain their original protocol values so cached scripts and existing chats on the same host keep working.

The SQL migration lock, Data Protection application name and console cookie name are stable across the rename. Changing the hostname requires a fresh console sign-in because browser cookies and widget storage are scoped to an origin. The public deployment uses https://blabbo.dev. Point new embeds and authentication callbacks at that domain.

## Bedrock knowledge early access

The **Knowledge** screen is available to configured early-access accounts. It uses managed knowledge bases in Northern Virginia (`us-east-1`). Owners can add up to five sources per library. The pilot supports public websites, uploaded documents, public document links, and pasted text. Document sources require configured storage. Each library has one Bedrock knowledge base. The sources keep their own connectors and ingestion jobs. The Knowledge screen can test passages and their original URLs as an assigned agent.

Open an agent's **Knowledge** settings and save its library assignments to the draft. Use **Preview** while signed in as the owner. **Require an assigned source for answers** gives a fallback when the documentation cannot answer or retrieval is unavailable. Expand **Knowledge sources** to inspect excerpts. Website and public document link citations open the original public source. Uploads and pasted text show their names without a storage link. The agent sends the current question to Bedrock and answers with its configured Anthropic model. Documentation turns use their own question and passages, with tools unavailable. A normal Preview turn can still use its configured tools and approvals.

New sources start private. No separate visibility action is required. In each agent’s draft, assign the library and check **Allow visitors to use** for the individual sources you want to share. Save and publish when the library is Ready. Preview can use assigned private sources. Duplicated agents require their own approvals.

Migration 0027 preserves current per-source visitor approvals and records the approved version of each source. Replacing an uploaded document withdraws that file’s approval as soon as Blabbo accepts the upload. Unchanged approved sources in the library remain available to visitors during the replacement. After indexing, approve the new version in each agent’s draft and publish. Adding or removing a source preserves unrelated approvals in both editors, Help and the management API. Link refreshes, text edits and website recrawls require fresh approval for each changed source. Full-library sync recrawls all websites. Withdrawing a single source affects that source across agents.

Widgets, managed hosted history, and host-owned turns all resolve libraries from the authenticated agent’s published configuration. They ignore library and AWS identifiers sent by clients. Hosted SSE sends a `citation` event with a `citation` object before the answer’s `delta` event. The object contains the index, URL, title, excerpt, and kind. Uploads and pasted text use kind `knowledge-file` and an empty URL. Public document links use kind `knowledge` with the original public URL. When the host allows read-only MCP tools, a separate step can collect live facts before the answer uses the documentation. The model that receives documentation has no tools. Tool requests can use verified ordinary context. Document-derived answers remain confined to the tool-free path. See [conversation continuity](conversation-continuity.md).

To withdraw a source from one published agent, clear its checkbox and publish. To withdraw it across agents, select **Withdraw visitor access everywhere** in **Knowledge**. **Update source** runs ingestion for that source. **Refresh document link** downloads a new copy of a public document and requires another update and approval. Use **Check source progress** while an operation runs and **Retry source** after an ingestion failure. Update attempts for the same source have a five-minute cooldown. Full-library ingestion and deletion pause retrieval for the library. A targeted operation on a ready library keeps unchanged approved sources available, including when indexing fails. The worker tracks document and library deletion until Bedrock confirms removal. Blabbo rechecks every source version supplied to the model before returning an answer. History recorded with source versions hides answers that relied on a withdrawn version and keeps answers supported by still-approved sources. Older history with library-level provenance still uses the library’s grant and sync checks. Public source URLs point to the original website or document. Previously delivered messages and history stored by the host can retain excerpts.

Both public widget layouts request early knowledge sections. The server releases only consecutive, closed text blocks with valid native references to retrieved passages, grouped at sentence boundaries. It checks the session, published agent and every source version used for the turn before each release, including sources that were never cited. These checks validate references and access. They cannot establish that every claim follows from the source.

To bound database work, at most 12 early sections are sent per answer. Uncited prose, invalid references or unexpected block order defer the remaining text until the usual whole-answer checks. Owner previews, hosted integrations and clients that omit `streamKnowledgeSections` keep their previous behavior. The widget displays source numbers while writing and receives source details only after final validation. If access changes, later checks stop delivery and the widget replaces the draft. Text already delivered while access was valid cannot be recalled.

Set these ASP.NET Core configuration values using environment variables.

| Setting | Value |
| --- | --- |
| `Blabbo__Knowledge__AwsAccountId` | AWS account that owns the managed knowledge bases |
| `Blabbo__Knowledge__Region` | `us-east-1` |
| `Blabbo__Knowledge__ServiceRoleArn` | Bedrock service role for managed public website sources |
| `Blabbo__Knowledge__RetrievalRoleArn` | Role assumed for user and visitor retrieval |
| `Blabbo__Knowledge__AzureFederationScope` | On Azure, the dedicated Entra resource audience followed by `/.default` |
| `Blabbo__Knowledge__WorkloadRoleArn` | On Azure, the AWS role assumed by the App Service managed identity |
| `Blabbo__Knowledge__MaxDailyRetrievals` | Deployment-wide UTC request limit, default 100 |
| `Blabbo__Knowledge__PilotAccounts__0` | Blabbo account UUID. Add numbered entries for other early-access accounts. |
| `Blabbo__Knowledge__AllowedHosts__0` | Exact public hostname approved for crawling. Add numbered entries as needed. |
| `Blabbo__Knowledge__AllowPublicWebsites` | When true, early-access users can add other public HTTPS websites after DNS and address checks. Defaults to false. |
| `Blabbo__Knowledge__DocumentBucket` | Account-regional private bucket `blabbo-knowledge-ACCOUNT-us-east-1-an`. Set to enable document uploads for early-access users. |
| `Blabbo__Knowledge__DocumentScannerPath` | Optional absolute path to `clamscan` with maintained signatures. PDF, Word, and HTML require it. |

On App Service, configure both federation settings to exchange a token from the app's system-assigned managed identity for short-lived AWS credentials. Use an AWS IAM OIDC trust that checks the exact Entra issuer, resource audience, and managed identity subject. For local tests, the AWS SDK credential chain accepts temporary credentials from the approved AWS CLI session. The identity needs permission to provision and manage the pilot resources, pass the Bedrock service role to Bedrock, and assume the retrieval role. Keep direct `bedrock:Retrieve` permissions on the retrieval role and restrict the role to the pilot's knowledge bases. Blabbo narrows each STS session to a single knowledge base assigned to the selected agent revision. Avoid granting retrieval through knowledge-base resource policies.

The pilot permits three libraries per account, twenty across the deployment, one manual sync attempt per source per five minutes, and one hundred evidence searches per library per UTC day. These usage limits bound the pilot's workload. AWS charges depend on actual indexed size and retrieval requests.

Blabbo checks indexing jobs in the background. The Knowledge page updates as they progress. Retrieval pauses during refresh and deletion. A failed refresh leaves its status visible for retry. When deleting a library, check progress until the row disappears. Blabbo keeps the AWS mapping until Bedrock confirms deletion. Finish deleting an account's libraries before removing the account from SQL. SQL stores the libraries, assignments, and usage counters. Transcripts retain answers and short excerpts for validated citations. Published history also records the grants and sync revisions used for each answer. Blabbo keeps the retrieved documents and native citation records out of subsequent tool-enabled requests.


### Release and monitor the pilot

Keep `PilotAccounts` empty until the live benchmark and isolation tests pass. Add the account UUID for the approved pilot owner only. After rollout, check the exact revision at `https://blabbo.dev/health`, then verify pilot sign-in, Preview, and an approved published chat. A separate account should lack the Knowledge controls. To pause pilot retrieval, clear the pilot account list and verify the App Service restarted on the same revision. The additive SQL schema can stay in place.

### Private document storage

Provision a general-purpose account-regional bucket with `scripts/provision-knowledge-bucket.sh REGION`. It uses S3-managed encryption, bucket owner enforcement, public access blocking, and an HTTPS-only bucket policy. The managed S3 connector requires the bucket and the Bedrock knowledge base to be in the same AWS Region. Leave document storage unset until the roles are ready. Grant the workload role `s3:PutObject` and `s3:DeleteObject` only for enabled document prefixes. Grant the service roles read-only access with `s3:GetObject` and `s3:ListBucket` restricted to the corresponding library prefixes. For the pilot, use `documents/ACCOUNT_UUID/LIBRARY_UUID/` with both UUIDs written as 32 lowercase hexadecimal digits. The retrieval role needs only Bedrock access. Keep object versioning disabled for this pilot so replacing and deleting a document removes the previous object.

The private document bucket and managed Bedrock pilot are in Northern Virginia (`us-east-1`). The AWS Organizations policy `p-hufrynnq` permits the required S3 actions in that Region for the Blabbo account and its named document bucket. The policy keeps those actions restricted for the other accounts and buckets.

Upload a file of up to 10 MB. Blabbo queues indexing after a successful upload or replacement and updates the library’s status when Bedrock finishes. Visitor access still requires explicit approval. Text and Markdown must be valid UTF-8. Configure a working ClamAV scanner with current signatures to accept PDF, Word (.docx), and HTML. Those formats are rejected when the scanner is unavailable or does not return a clean result. Replacing a file writes a new S3 key and removes the old object. Removing a file immediately excludes the library from retrieval and deletes the S3 object. A subsequent sync removes the indexed content. For an interrupted upload, retry using the same file type or remove the incomplete source.

For a public document link, enter the direct HTTPS URL of a supported file, such as an anonymous Azure Blob URL. Blabbo downloads up to 10 MB through the guarded outbound client. Credential-bearing links, query strings, redirects, and private hosts are rejected. **Refresh document link** fetches a new copy before you sync. Pasted text accepts up to 100,000 characters. Edit it with **Replace text**, then sync.

For websites, choose **This page only**, **This page and its section**, or **Whole site on this host**. Whole-site crawls start on the host’s homepage. Section and host crawls are limited to two link levels and eight followed links per page. The managed crawler retains Bedrock’s robots.txt checks. Blabbo also validates the host and path of returned passages before use.

Run the opt-in `LiveSourceImportTests` with the same disposable database and AWS role inputs as `LiveUploadTests`. Set `BLABBO_TEST_IMPORT_LINK` to the synthetic public Azure Blob file and `BLABBO_TEST_IMPORT_SITE` to a fixture website section. The test verifies the document link, pasted text, an included child page, and an excluded sibling page.

Run the opt-in `LiveUploadTests` against a disposable SQL database and the private Virginia bucket. Provide `BLABBO_TEST_UPLOAD_LIBRARY` with a disposable library UUID, `BLABBO_TEST_UPLOAD_SERVICE` with a service role scoped to that fixture library’s document prefix, and `BLABBO_TEST_UPLOAD_RETRIEVAL` with a test retrieval role. The test uses live S3 and Bedrock, and a deterministic Claude fixture to check citation formatting. After the test, remove the fixture knowledge base and roles, and verify its S3 prefix is empty.

Run `AWS_REGION=REGION python3 scripts/test-knowledge-s3.py BUCKET --storage-only` to verify the S3 permissions with temporary roles and synthetic files. Omit `--storage-only` in a Region with managed Bedrock to verify retrieval from two S3 sources in one library and deny cross-library reads with scoped STS sessions. The full run also replaces and deletes a fixture document and verifies both changes in retrieval after syncing. The script removes its files, roles, and knowledge bases.

For the opt-in `LiveWebsiteEvidenceAppearsInTheAssignedAgentTest`, set `BLABBO_TEST_SECOND_WEBSITE_SOURCE` and `BLABBO_TEST_SECOND_WEBSITE_JOB` to test retrieval from the second pre-indexed website in the same library.

Run the opt-in `LiveBedrockClaude_PublicDocumentationBenchmarkAndPublishedAccess` test against a disposable SQL database, a managed Bedrock web crawl of the Blabbo README, and two other disposable knowledge bases for scope checks. Set the test-only Claude key and fixture identifiers through the local test environment. Never put them in tracked files. The test reports supporting passage coverage, valid citations, refusals, latency, token usage and retrieval counts. Separately check AWS denies actual `Retrieve` calls from sessions scoped to the wrong knowledge base.

The deployment-wide retrieval ledger is charged before the upstream call and survives library deletion. Each reservation allows one Bedrock retrieval attempt. Use the per-library count and daily ledger to reconcile retrieval volume. Application logs record aggregate latency, passage counts and AWS failures. They omit queries and passages. Compare metered requests and raw indexed source size with [Bedrock pricing](https://aws.amazon.com/bedrock/pricing/). Claude usage is charged to the agent owner's Anthropic account. Allow for cloud billing reporting delays when comparing estimates with posted charges.

## Conversational knowledge retrieval

Published knowledge agents use conversation context by default. Monitor rewrite latency, token usage and retrieval quality. To disable the protected host window, contextual rewriting, list references and expanded evidence selection globally, set `Blabbo__Knowledge__ConversationMemory=false` and restart. Remove the override to restore the default. The former per-agent follow-up allowlist is ignored. This switch does not change library access or visitor approvals. See the [benchmark notes](benchmarks/knowledge-followups/README.md).

## Agent capacity alerts

The agent editor sets the warning percentage (80 by default), daily token notification budget (zero disables), and hosted daily enforcement. Hosted monitor-only mode still records every turn against the shared agent total. Public widget turns continue enforcing their daily cap against that total. Use separate agents if the two surfaces need separate allowances. Hourly protections remain enforced. A hosted user is the signed user ID rather than a network address.

Migration 0039 adds incident history. Set `AgentAlerts__ExpandedAgentIds` to a comma-separated list of exact agent IDs for the pilot. An empty setting disables new history and additional hourly and provider signals. The existing alerts keep running. Drafts have separate IDs. The measurement pilot uses a separate setting. Clear the alert setting and restart to roll back the pilot. Restore newly relaxed daily limits in the editor and publish before rolling back the app.

Each threshold transition starts an incident. Repeated daily scans do not increase the count. Repeated hourly observations and busy responses update the incident until a new transition or recovery. A rejection burst includes its initial window. Provider recovery records the end of the quiet period. No vendor quota or visitor identity is inferred. Incident summaries expire 30 days after the last occurrence. Delivery remains best effort. State and summaries commit together before notification.

Set AgentAlerts__Webhook to a trusted operator-managed HTTPS receiver. Keep this endpoint in secret configuration. Without it the service logs warnings only. The payload contains agent ID, resource, current value, capacity, threshold percentage and UTC timestamp. Use the receiver to route messages to authorized recipients. No prompt, shopper identity, workspace secret or provider credential is sent. Redirects are disabled.

Migration 0037 stores one alert-state row per agent and resource. Daily turn and token totals are scanned once per minute. Only a higher threshold produces a notification in the same UTC day. A first observation at 100% only produces the 100% notification. Session and user limits still run per worker. Hourly alert state resets after one hour without a threshold observation.

| App setting | Default | Purpose |
| --- | ---: | --- |
| `AgentAlerts__RejectionThreshold` | 5 | New rejected turns needed to open an incident (1–10000) |
| `AgentAlerts__RejectionWindowMinutes` | 5 | Rolling interval per agent (1–1440 minutes) |
| `AgentAlerts__RecoveryMinutes` | 5 | Quiet interval after the last provider busy response (1–1440 minutes) |

A rejection alert can fire again after the count falls below threshold and new rejections cross it again. Historical daily rejection totals are never replayed. Provider throttling opens one incident per agent and sends a recovery signal (level zero) after the quiet interval on the next scan. Recovery means no new busy responses were observed. No synthetic traffic is sent.

The former cooldown setting is no longer used. The service commits alert state before delivery to suppress duplicates after restart. Input and webhook queues are bounded and in memory. Abrupt shutdown may lose unprocessed events or pending deliveries. HTTPS delivery has three attempts. Monitor delivery warnings.

### Azure Monitor

The queries in `scripts/monitoring` use the production App Service resource ID in place of `{site}`. Use stateful log alerts with automatic resolution, evaluated every five minutes. Azure controls email recovery timing separately from the webhook quiet interval.

| Rule | Severity | Window and dimensions |
| --- | --- | --- |
| warning | 2 | 10 minutes, query range override P1D, split by agent, resource and threshold |
| provider | 2 | Five minutes, app-wide provider throttling, automatic resolution |
| critical | 1 | 10 minutes, 20 combined failed requests or failures in five distinct minutes |

Use row count greater than zero for all three rules. The critical rule counts raw operational events across agents. The warning rule ignores the legacy daily rejection reminder and deduplicates daily allowance logs across the UTC day. The provider rule uses request failure logs to keep the incident open during continued throttling. A substantial incident can trigger both a provider warning and a critical alert.

## Turn measurement pilot

Migration 0038 adds a separate measurement store. Set `Blabbo__Metrics__AgentIds` to a comma-separated list of root agent GUIDs and restart. The default is empty. Only list synthetic pilot agents during validation. Remove the setting and restart to stop collection. Expiry continues hourly. Roll back the application if needed and leave the additive schema installed.

- The runtime counts authenticated or session-bound turn attempts, including validation failures after resolving the agent. Authentication failures, missing conversations, generic HTTP limits and other requests outside turn handling are excluded.
- Surface values are `widget`, `managed` (Blabbo history), `host` (host history) and `account` (private Help). Filter by `Traffic='visitor'` for customer activity. Other categories are `preview`, `draft-test`, `published-test`, `regression`, `continuation` (tool decision) and `help` (including the configured site Help agent). Private Help is attributed to the site agent, never the inspected customer agent.
- Sum Accepted across **all** categories for reservations. QuotaRejected counts only rejections that call the accounting service. Other denials appear by outcome with Accepted zero. Calls includes retries. A continued tool action adds tokens but no new reservation. Grounded means a verified citation was returned, not that the answer was correct. The eligible knowledge denominator includes grounded, no_evidence and uncited. Keep clarify, awaiting_approval, cancelled and errors separate.
- Timing uses elapsed milliseconds from turn handling to first generated text and completion. Buckets are inclusive upper bounds, 0 means above 120 seconds, and -1 means no text. Timings describe server work, not confirmed receipt by a browser. The first observed time is the earliest sample, not proof of complete coverage.
- Writes use a bounded 1,024-entry process queue and transactions of up to 128 items, with three attempts. There are no extra provider calls. SQL deduplicates request IDs for 48 hours and rejects older submissions. Daily buckets cover the last 90 UTC days. Deleting a root agent clears its measurements. No public metrics endpoint is enabled.

### Check a pilot

Record daily counters before the run. Use an isolated agent with no competing requests. Send known turns in all three modes, a preview, and a saved test. Include a blocked request. Wait for completion and queue drain. Bind the verified account, root agent and UTC day in these operator queries.

```sql
SELECT AgentId,Revision,Surface,Traffic,Outcome,SUM(Requests) Requests,
       SUM(Accepted) Accepted,SUM(QuotaRejected) QuotaRejected,SUM(Calls) Calls,
       SUM(Retries) Retries,SUM(InputTokens) InputTokens,SUM(OutputTokens) OutputTokens
FROM dbo.TurnMetricDaily
WHERE AccountId=@account AND RootId=@root AND DateUtc=@day
GROUP BY AgentId,Revision,Surface,Traffic,Outcome;

SELECT AgentId,FirstSeenUtc,TurnGap,RejectionGap,InputGap,OutputGap
FROM dbo.TurnMetricCoverage
WHERE AccountId=@account AND RootId=@root AND DateUtc=@day;
```

Compare the change in gaps with the pre-run snapshot. Zero gaps mean agreement with UsageDaily for those counters. Missing first observation, any nonzero gap, a partial rollout day, a worker crash or a dropped-sample warning means coverage may be incomplete. Validation failures without a corresponding quota write cannot be reconstructed. In-flight requests and turns spanning midnight can temporarily or permanently differ because existing token accounting uses the completion day and measurement uses reservation day. Inspect both days. Never backfill by charging a turn. If discrepancies persist, stop collection and inspect the worker logs before expanding the pilot.

### Owner analytics (Phase 4A.2)

The agent menu and authenticated page are enabled by default. Set `Blabbo__Analytics__Enabled=false` and restart to hide both independently of collection. Re-enable by removing this setting. This release adds no migration, worker, provider calls or data collection. Measurement and expanded incident history still require their independent agent lists. Leave those lists unchanged outside pilot verification.

Reads use the signed-in account and active agent, up to 90 UTC dates in TurnMetricDaily, usage for the root and related drafts, eight recent root incidents and at most 500 retained diagnostic summaries. No protected knowledge, source names or message bodies are needed. Diagnostic samples lack a reliable traffic dimension, so their cost and conversation figures are explicitly separate from filtered totals. Pricing uses the same historical assumptions as the response inspector.

For live verification, wait for the new worker to load both pilot lists before sending a measured sequence. Compare daily totals and gaps using the queries above. Expect partial coverage for mismatches even when filtering to a single mode. Check the limits and trace links, a second account and a signed-out session. If dashboard queries fail, hide the page, monitor SQL latency and leave quota enforcement unchanged.

PR #95 verification on 2026-12-31 (revision `d951445`, deployment 53012132671) recorded one daily warning at 65% and one at 100%. Both paths blocked at three turns. After managed opt-in a hosted turn succeeded and the widget remained blocked. Four accepted turns, five rejections and a one-turn startup collection gap (229 input and 5 output tokens) were reconciled. The disposable agent and integration were removed, temporary keys revoked and both pilot settings restored.

### Owner email alerts (Phase 4A.3)

[Dashboard deployment](https://github.com/max-szczurek/blabbo/actions/runs/53016484787) on 2026-12-31 served `5fa4c00` and published the matching manual. A disposable pilot recorded two accepted widget turns, one daily rejection, 458 input and 11 output tokens, one daily incident and no counter gaps. Both navigation links and access denial checks passed. The test agent and settings were removed.

Migration 0040 adds preferences and a delivery queue. Owner email starts disabled. Configure the existing SendGrid account sender and HTTPS public base URL. Keep Analytics enabled. Set `AgentAlerts__ExpandedAgentIds` to the approved pilot root IDs and `AgentAlerts__OwnerEmailEnabled=true`, then restart. Only subscribed owners of listed agents can receive email. The operator webhook and measurement settings are independent.

After owner approval, subscribe the pilot for one incident type and request a single test. Confirm actual receipt separately from provider acceptance. Follow the signed-in Analytics link, mute and verify another test is unavailable. Unsubscribe, restore the pilot settings and confirm health. Set `AgentAlerts__OwnerEmailEnabled=false` and restart to pause dispatch independently. In-flight sends may finish. Leave migration 0040 installed if rolling back.

The worker checks every 30 seconds. It reads committed, unrecovered incidents up to a day old after the most recent opt-in. The incident ID prevents duplicate queue entries. A one-hour cooldown applies per agent and resource unless severity rises. Tests are limited to one per agent per 15 minutes. Each attempt checks the subscription version and verified recipient. HTTP 429 and server errors retry after two and ten minutes, with three total attempts. Other rejections fail. Timeouts, uncertain transport results and abandoned sends after five minutes become Unknown to avoid automatic duplicate delivery. A pause can delay messages up to one day. Delivery activity expires after 30 days in hourly batches. Deleting an agent removes both preferences and delivery rows.

### Knowledge gaps (Phase 4B.1)

[Owner alerts deployment](https://github.com/max-szczurek/blabbo/actions/runs/53019657072) on revision `a3668c0` applied migration 40 and published the manual. A disabled pilot subscribed to daily turns. One test was accepted on its first attempt and confirmed in the inbox. Mute persisted and removed the test button. Unsubscribe cleared the subscription. The agent and both pilot settings were removed with no remaining preference or delivery rows.

Migration 0041 adds a nullable review state to existing diagnostics and an account, agent and timestamp index. No new text store, scheduled jobs or model calls. The view requires an active owned agent, Analytics and knowledge access. The newest 500 retained reports are sampled before selecting traffic. Text is looked up by conversation and turn on demand. Reviews apply to exact groups and a stale submission requires a reload. Expiry deletes the review with the trace.

Set `Blabbo__Analytics__GroupQuestions=false` to show occurrences separately or disable Analytics to hide the view. Neither change affects retrieval or incident recording. Leave the additive schema in place for rollback. Verify with two equivalent unsupported questions and a supported control in a disposable pilot conversation. Check the sample link, traffic separation, review and reopen. Never grant visitor access as part of this check.

On 2026-12-31, revision `5eb2acc` ran migration 0041 and published the matching manual. Two equivalent unsupported private questions on disabled Support Buddy grouped as two occurrences of one uncited gap. A cited README control stayed out. The sample trace, review after refresh, reopen and dismissal worked. The visitor view had no test reports.

### Source performance (Phase 4B.2)

Uses the existing protected diagnostic payload and expiry. No migration, provider calls or separate source history. Search reports are filtered by traffic after selecting up to 500 recent accessible diagnostics. Treat missing or unreadable attribution as unknown. Only current source versions and matching visitor grants count for published traffic. Private previews use current draft assignments. Counts are per turn and include focused retries once. A suggestion needs 20 selections over at least seven days, under 10% cited and no unknown reports in that view.

After deployment use a disposable pilot agent and two synthetic documents. Approve only one for visitors. Compare private previews, published tests and visitor traffic. Replace one file and check that the prior version disappears while unrelated current approvals retain their counts. Disable the test agent and clean up. Set `Blabbo__Analytics__SourcePerformance=false` to hide the report and stop recording its additional protected fields while keeping overall metrics and diagnostics. Existing reports expire normally.

On 2026-12-31, [#99](https://github.com/max-szczurek/blabbo/pull/99) deployed as `088fd13` in [run 53046266155](https://github.com/max-szczurek/blabbo/actions/runs/53046266155). The public manual and policy bundle matched Help's published digest. The two-document QA preview cited both files. Two fresh visitor sessions produced one cited guide answer and one fallback. Visitor analytics contained only the guide (2 retrieved, 2 selected, 1 cited). A temporary private passage was cited once, replaced and retrieved by its new content through Find passages. Its old counts disappeared. The two original preview rows and published guide counts were unchanged. An extra in-progress visitor attempt hit the agent's daily cap (429), so this run did not measure live retrieval mid-replacement. No limits were changed. The agent was disabled again, the temporary connector removed, the library Ready and the original approval and index fingerprint unchanged.

### Visitor feedback (Phase 4C)

Migration 0042 adds per-agent enrollment, eligible reply records and a separate protected comment table. The default agent list is empty. Set `Blabbo__Feedback__AgentIds` to a comma-separated list of root agent UUIDs. With Analytics enabled, each listed agent's owner can turn on **Visitor feedback** from Analytics. No draft publication is required. Keep the pilot restricted to test agents until opt-in, write latency and rejection rates are verified.

- `Blabbo__Feedback__Collect=false` stops offers and new or changed votes. Removal remains available to an authenticated caller with a valid reference on an active pilot agent.
- `Blabbo__Feedback__RenderWidget=false` suppresses new widget invitations and their restoration independently of the hosted API. Previously issued references remain valid. Reload the widget to clear existing controls.
- Turning off feedback in Analytics leaves existing results available until expiry. Removing the root from the pilot hides the report and blocks submissions. To roll back code, leave the additive schema in place and ensure the expiry job continues or schedule cleanup of retained data.

Each eligible completed reply makes one conditional insert. The app skips the invitation on storage failure and applies a two-second deadline. The response row contains a session or hosted audience digest, scope, channel, reply time and nullable vote. A managed conversation ID allows deletion checks. Host-owned turns need no chat transcript. Counts come from current votes. Free text is encrypted with ASP.NET Core Data Protection and queried separately for the owner. Requests are limited to 20 attempts per audience per minute on one instance. Use a distributed limiter before scaling out. No extra model calls or turn reservations. Expiry runs hourly in batches of 500, including replies from deleted conversations. Deleting an agent removes its settings and feedback.

Verify on a disposable agent with a public widget. Check default off, opt in, submit and change a rating, verify the comment as owner, refresh as the same visitor, remove the rating and confirm the owner totals. Check a second session cannot change the first rating. Disable feedback and clean up the test agent. For backend clients see [hosted examples](hosted-integrations.md#visitor-feedback).

Production check for [#100](https://github.com/max-szczurek/blabbo/pull/100) · [deployment](https://github.com/max-szczurek/blabbo/actions/runs/53058192690) · `18082ca`. Health reported the expected revision and a current Help manual. One synthetic Haiku widget reply was eligible. The owner enabled feedback, saw a duplicate upvote count once, confirmed literal comment text, then saw one changed downvote and finally zero ratings and comments. Another session received 404. Saved history excluded comment text. Feedback actions added no model requests. The disposable agent was disabled and deleted, its feedback rows removed and the empty enrollment list restored. Health recovered after a brief timeout during the enrollment restart.

### Private saved test suites (Phase 4D)

Migration 0043 adds `SuiteRuns` and a filtered unique index for one active job per root agent. Existing saved cases work without backfill. Enroll only a disposable knowledge pilot agent by setting `Blabbo__Suites__AgentIds` to its root UUID (comma-separated for multiple agents). The default list is empty. Knowledge access, diagnostics and the normal provider credentials are required. To stop new runs and stop active suites between requests set `Blabbo__Suites__Enabled=false`. Individual replay remains available. Allow in-flight work to settle before rolling back the binary. Leave the table in place.

The preflight uses the target revision’s daily turns and the tighter of shared and per-library daily search capacity. It checks configured hourly ceilings, without reserving quota. The regular preview path enforces live limits, counts regression turns and never invokes tools. A protected ten-minute review binds the account, root, test IDs and revision fingerprint. Its random ID doubles as the job primary key. One worker per instance claims queued work conditionally. A queued run older than 15 minutes expires on pickup. Each turn checkpoints before sending. A running job with no checkpoint for five minutes becomes interrupted on the next sweep. Never reset it to queued. The provider may already have billed the request.

The worker clears protected client context on termination. The diagnostics sweep removes inactive summaries after the configured diagnostic retention period (1–30 days). Deleting a test removes its definition and comparison. Its identifier and status can remain in the run summary until expiry. Deleting the agent removes all runs. Monitor worker warnings, queue age, shared retrieval usage and regression traffic during the pilot.

After deployment, enroll one approved pilot agent and confirm a small suite with a cited follow-up, expected fallback and deliberately failing check. Refresh during execution and compare daily usage, test traffic, results and the publication state. Verify stale status after a private edit, confirm another agent has no batch controls and remove enrollment after the check.

Production check for [#101](https://github.com/max-szczurek/blabbo/pull/101) · [deployment](https://github.com/max-szczurek/blabbo/actions/runs/53076234967) · `492f058`. The Help worker verified the old manual during indexing and published the new digest. A disabled unpublished pilot agent with one private README and zero visitor approvals completed all three cases. The cited widget follow-up and fallback passed. The impossible phrase failed as expected. Four charged turns cost an estimated $0.006313 for model usage versus $0.006269 estimated before confirmation, excluding search. Reload preserved progress and a private description edit marked all three results stale. With the separate metrics pilot enabled, one selected replay added one regression turn and zero measured visitor turns. The correct fallback took 6,625 ms versus 2,429 ms and flagged Review ($0.001644 estimated). The initial four replay turns predated metrics enrollment and were verified against daily usage. The agent and test rows were removed and both empty lists restored.

### Help performance reports (Phase 4E.1)

The existing My agents endpoint requires the Blabbo Help viewer, a valid console login, an active account and the selected root agent. Server-side report queries use the same owner filters and retention as Analytics. They do not call Claude, run tools or reserve a paid turn. The private tab history can hold the response and filtered link. Analytics exchanges are excluded from subsequent model messages. Gap examples and feedback comments remain on their owner pages. No new schema or data collector is required.

Set `Blabbo__Help__Analytics=false` to stop new Help reports independently of the dashboard, diagnostic collection and ordinary settings help. Existing analytics, knowledge, source performance and feedback enrollment checks still apply. After deployment, compare unanswered and blocked counts with the linked views, check a second agent, and sign out to verify access ends. Check partial coverage and missing prices before drawing conclusions.

### Help improvement reviews

On the Phase 4E.1 release `a54746f`, Support Buddy showed three preview diagnostics and two citation occurrences in Help. The dashboard had zero open occurrences and one closed group. Phase 4E.2 separates reviewed and dismissed occurrences from open gaps and checks question availability without returning visitor text. Always compare occurrences with occurrences, not grouped questions. The pilot had no measured visitor requests, collection off and 0 of 500 daily turns. The linked report required sign-in again after logout.

Set `Blabbo__Help__Improvements=false` to stop new improvement reviews, guided source additions and Help test actions while keeping read-only analytics. Existing checklists and ordinary editor actions remain. Already-started provider requests may incur costs. No migration or batch suite enrollment is required. Only fresh in-session findings have an action. The server rechecks the current report and assigned source revisions. New synthetic tests share the 100 saved tests per agent. Saving and running are separate reviews. The comparison replaces the last protected result and uses existing isolated preview controls.

Pilot acceptance after deployment should compare open and closed counts, decline a checklist, recheck unchanged settings, approve a checklist and a scoped draft edit separately, then save and run a synthetic test with separate consent. Check the result and no change to visitor permissions or publication. Verify a second agent and signed-out access. Use the flag before rolling back binaries because earlier versions may not recognize the new step names.

### Comparison evidence and scroll behavior · 4F.1–4F.3

Migration 0044 adds nullable evidence and expiry columns plus a filtered index to RegressionCases. No backfill. A completed single, suite or Help comparison atomically replaces the metrics and evidence for that case. Evidence uses the existing account, agent and test scoped Data Protection keys. It contains display answers and cited excerpts, never raw search results. The pre-encryption limit is 128 KiB for all turns combined. Allow for encryption and encoding overhead. With 100 tests per agent the raw evidence limit is 12.5 MiB. Test lists and suite preflight omit the payload.

Set `Blabbo__ReplayEvidence__Write=false` to stop retention on new runs. Set `Blabbo__ReplayEvidence__Read=false` to hide existing evidence. Both default to true within the knowledge pilot. Metrics remain available. The hourly diagnostic cleanup clears expired payloads even when reads and writes are off. Reads enforce the 30-day limit immediately. Keep the migration and cleanup task in place during rollback. To roll back display behavior, revert the comparison renderer and scrolling changes together with their asset references.

Verify the Help card and saved result with a private file. Open its numbered reference and compare the filename and excerpt, then reopen the saved result without running again. Check that changed sources hide evidence, an unrelated agent cannot read it and a guest must sign in. Check a short report after cancellation, a long reply while scrolled up and a narrow viewport. Ask before each paid run, source change and cleanup operation.

### Signed-in Help history

Apply migration 0045 before starting the web app. History requires explicit opt-in for the authenticated account owner. The service protects each transcript using ASP.NET Core Data Protection with owner, account, consent, agent and thread identifiers. Keep the key ring available across restarts. Loss of the key ring makes old messages unreadable. The owner-only list decrypts up to 30 chats on demand and returns a short preview from the first retained question and latest saved reply with the exchange count and timestamps. No separate plaintext index or model request is used. Existing agents only, 30 chats per account, 20 eligible exchanges per chat, 1,000 question characters and 4,000 answer characters per exchange. Expiry is fixed at 30 days from creation. Reads enforce expiry immediately and the hourly cleanup deletes expired rows.

Set `Blabbo__Help__History__Read=false` to hide archived messages or `Blabbo__Help__History__Write=false` to pause recording. Both default to true and neither turns on history for a user. Clear and disable remain available during a pause. Leave the schema and cleanup worker in place. Concurrent continuations from stale tabs start a separate chat. A stale or deleted test never replays a provider request. Monitor history save warnings without logging message content.

### Comparison cost reviews

Apply migration 0046 before rollout. Each approved individual comparison atomically records a random ID and creation time in ComparisonReceipt. The hourly sweep removes receipts older than one day. Signed reviews expire after ten minutes. Keep the table and cleanup during rollback. Existing suite jobs use the run ID for deduplication and Help reviews consume the server-side approval once. Ask owners to review again after an update.

ComparisonPrice uses the local saved model catalog and the historical inspector rates. Change its pricing version when the assumptions change. Prior combined estimates remain labeled as historical. The estimator only prices supported model usage, showing retrieval separately. It uses compatible test metrics first, then up to 50 recent diagnostic records restricted to the same owner, agent and revision. Review does not refresh credentials, reserve capacity or call a provider. For an approved run compare estimated and recorded model amounts and the search count with its planned maximum. Record unavailable usage as unknown.
