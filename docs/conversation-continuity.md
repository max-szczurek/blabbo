# Conversation continuity

## Why conversation history has two views

Previously the hosted runtime dropped every earlier message after an agent first published knowledge. The managed runtime removed whole documentation turns, including the original questions. The resolver saw four truncated user questions and almost no assistant context. The grounded model received fresh excerpts and the latest question. Even after detaching all libraries, the publication flag kept the hosted history and receipt restrictions in place.

Those filters addressed a real risk. An earlier answer can contain withdrawn information or instructions copied from a document. An external transcript can also claim that the assistant named a record or approved an operation. Passing the transcript intact to tools would let old data influence new actions. A running model-generated summary would add a call and create another copy that needs the same access checks.

Blabbo instead derives two views from existing messages or the host's encrypted continuation. No additional model maintains memory.

| Consumer | Context |
| --- | --- |
| Ordinary managed chat, web search and tools | Existing provider blocks grouped by turn, including ordinary tool calls and results. A neutral assistant message replaces restricted output. The original user question survives. |
| Host-owned chat after knowledge publication or with write tools | Authenticated ordinary exchanges and earlier user requests from the thread. Document answers become neutral placeholders. Unverified prior questions can help a tool-free fallback. |
| Read-only hosted MCP planner | Current question and ordinary context. No passages, grounded replies, search interpretations or protected list labels. Existing workspace binding, tool allowlists and read-only checks still apply. |
| Follow-up resolver and grounded model | Bounded user questions, ordinary final answers and, for dependent questions, revalidated grounded answers. History is untrusted context for preferences, references, corrections and prior attempts. Only fresh documents can supply citations. |

A managed window joins completed user and final assistant messages by account, conversation and turn after the caller's ownership check. It omits incomplete replies and raw tool results. A host keeps the existing [thread and continuation fields](hosted-integrations.md#follow-up-on-a-list-in-a-knowledge-answer). Data Protection binds the envelope to the authenticated identity and thread. The envelope carries visible text and provenance, never credentials, raw files, raw tool payloads or the original retrieval blocks. Older list tokens remain readable. A valid token proves provenance, never authorization.

## Source changes and transitions

The sticky publication flag remains a replay safeguard. Current assignments govern retrieval. With no active assignments, optional knowledge falls through to ordinary chat. Required grounding fails closed. Republishing drops protected host replies while preserving ordinary context. The managed path checks each restricted reply against all its source versions, sync identifiers and grants. Missing metadata, invalid reads and replaced or withdrawn sources suppress the affected answer. Earlier questions and unrelated ordinary replies survive.

The resolver's dependencies travel with the answer along with every supplied passage, including uncited passages. Checks run again before search when needed, after retrieval, during provisional section delivery and before returning the final answer. Revoking an upstream source can therefore hide later dependent replies too. A selected numbered item uses a protected label and fresh search. An ordinary list can survive an intervening policy question and route back to ordinary tools. Ambiguous or expired knowledge references require clarification.

Optional knowledge lets a newly attached file or explicit page snapshot use the existing read-only path. For a pure live-data request the read-only planner can select ordinary execution before seeing any passages. For irrelevant evidence an exact uncited abstention can return control to ordinary execution if there was no live tool call or protected list selection. The runtime discards the document model's text. It never copies generated tool names, arguments or rewritten queries into the ordinary loop. Required grounding retains the citation and refusal policy. A single request does not combine native attachment blocks with cited document generation. For tool actions that need a name known only from a protected source, ask the user to supply it.

## Follow-up and tool routing

Published knowledge conversations with memory enabled resolve each subsequent request in context. The tool-free model returns NEW for a standalone topic, EDIT with a search query for a transformation, a resolved question for a dependent follow-up or CLARIFY for an ambiguous reference. A verified list selection still resolves directly. Short opening questions skip resolution. A new topic uses the visitor’s wording and drops prior grounded text. Resolution is metered and adds latency.

An edit reuses only the latest visible answer after access validation, skips tool planning and searches the current sources. The answer model receives the original formatting request. It must support claims with fresh citations. The retry can include the same revalidated text to revise, never the failed generation. Expired or withdrawn replies cannot supply edit text. The bounded window can clip long answers but preserves their original approximate word count. Edits are buffered until complete. If generation reaches the response limit, one shorter retry with current evidence can return fewer words than requested. See [live measurements](benchmarks/knowledge-followups/context.md).

With optional knowledge, the hosted read-only planner must explicitly mark a lookup as mixed when it needs both documents and live data. An ordinary tool request goes back to the normal agent loop before execution. That loop plans its own call using its existing permissions and approval checks. Where an ordinary list is in context, the document model is asked to answer incidental policy questions in prose. This reduces competing lists. A new list can still change what a later ordinal refers to.

## Cost and limits

- Store at most 16 recent exchanges in the compact view. Keep at most 1,600 UTF-16 characters per question or answer and 8,000 total before JSON encoding. Clipping keeps both ends. For host storage, evict oldest exchanges until the encrypted token fits 16,384 characters. Heavy escaping or many source grants can reduce the usable window.
- The eight-turn troubleshooting test has about 475 characters of prior JSON at the last turn. At an illustrative four English characters per token, that is roughly 120 input tokens per consumer. A full text window is roughly 2,000 tokens plus serialization overhead per consumer. A rewrite, planner and answer may each use a view. Multiply additional uncached input tokens by the selected model's per-token input rate. This estimate varies with language and escaping. It is not a measured provider bill.
- Ordinary turns add no inference round for memory. A managed knowledge turn adds a bounded history query and, for protected replies, a batched source check. Host-owned turns use local encryption and the same grant checks. A short follow-up can still incur the existing rewrite call. A verified ordinal skips that call. An optional abstention can cost an extra answer round. Static instructions stay ahead of turn-specific data. Actual latency and cache hit rates require a live benchmark.
- Per-attempt usage is opt-in for both hosted history modes. The same meter updates aggregate tokens once per request, including partial streams. A failed attempt with missing counters is incomplete. Disconnection can prevent receipt delivery. Provider usage excludes storage, retrieval and external service charges.

## Rollout and verification

No schema migration, new secret or mandatory request field is required. Use the existing shared, persistent Data Protection key ring across replicas. Keep continuations server-side, clear them at thread reset and never log them. Deploy Core and Web together. The existing `Blabbo__Knowledge__ConversationMemory=false` switch disables the compact knowledge window, hosted continuation generation, rewriting and protected list selection. It does not disable source authorization or opt-in accounting.

Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~ContinuityTests` for scripted multi-turn scenarios. These exercise real orchestration with simulated search, model and MCP boundaries. Before release run the SQL integration suite against a disposable database and [repeat the three-mode live benchmark](benchmarks/knowledge-followups/README.md). Check answer quality, latency, receipts and source withdrawal independently. Scripted tests verify what the model receives and what callers can observe. They cannot establish real-model answer quality.
