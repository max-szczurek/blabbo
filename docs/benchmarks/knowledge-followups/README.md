# Knowledge follow-ups

See [longer knowledge answers](length.md) for the latest three-mode results, [contextual edits and policies](context.md) for the previous run, the [fixed-budget evidence benchmark](selection.md) for the matched baseline, the [Inventory and Commerce replay](replay.md) for the previous run and [Phase 4 long conversations](long-conversations.md) for the original baseline, questions and grading rules.

Conversational retrieval is enabled by default for published knowledge agents. Set `Blabbo__Knowledge__ConversationMemory=false` to disable it globally. The original pilot allowlist no longer applies. Existing library access, approval, identity and model restrictions still apply.

Published agents use a [bounded conversation window](../../conversation-continuity.md). A likely follow-up can use revalidated prior replies as well as user questions. Short first questions generally skip rewriting. Subsequent messages and opening questions longer than 500 characters go to the resolver, which sees the first and last 2,000 characters and has a 768-token output budget. Verified list references use a label directly. The linked comparison covers all three modes.

## Paired comparison

Both runs used the same 10 three-turn conversations per mode with an isolated SQL database, a freshly indexed Blabbo manual, one unapproved synthetic file, live Bedrock managed retrieval and Claude Haiku 5.5. The application ran in process. Times include remote service calls through the last response byte, excluding setup and browser transit. The baseline used 88992fd. After starting the Phase 2 run we added a redundant SQL account predicate and guarded short substring selection for the in-memory test provider. The SQL suite covers these changes.

| Measure | Phase 1 | Phase 2 |
| --- | ---: | ---: |
| Widget follow-ups | 14/20 | 18/20 |
| Blabbo-managed hosted follow-ups | 14/20 | 17/20 |
| Host-managed follow-ups | 13/20 | 16/20 |
| All follow-ups | 41/60 | 51/60 |
| Opening questions | 24/30 | 29/30 |
| All turns with a manual citation | 90/90 | 89/90 |
| Follow-up median / p95 | 4.77 / 6.54 s | 5.34 / 7.59 s |
| All-turn median / p95 | 5.01 / 7.14 s | 5.44 / 7.75 s |
| Claude calls | 90 | 147 |
| Uncached input / output tokens | 223,596 / 67,837 | 235,148 / 75,053 |
| Cache read / write tokens | 94,429 / 1,061 | 94,429 / 1,061 |
| Estimated retrieval + model cost | $0.1474 | $0.1521 |

[Paired measurements](comparison.csv) use one-based turn index k. A pass requires a correct applicable answer and manual citation. A list counts if it explicitly answers the intended question. Grading was manual against the [rubric](rubric.tsv). Each prompt ran once per mode. Fresh indexes, model variability and service latency can change outcomes. In particular, no opening turn used a rewrite. Do not attribute opening gains to memory.

Fourteen follow-ups improved, four regressed. All modes now resolved the Word size limit, widget path, newest reset link and fixed history owner. All missed login-protected crawling and regressed on removing an Anthropic key. Host-owned history also missed single-page crawling. Only the widget recovered the 40-message limit. One host-owned opening returned unavailable. No private test marker appeared. Keep the pilot narrow until each mode meets 18/20 and regressions are understood.

Estimated costs assume one [Bedrock Retrieve](https://aws.amazon.com/bedrock/pricing/) per turn at $0.001 and [Haiku 5.5](https://platform.claude.com/docs/en/models/haiku-5-5/overview) at $0.10 input, $0.50 output, $0.01 cache read and $0.125 five-minute cache write per million tokens. Excludes infrastructure, storage, setup, retries and taxes. No invoice reconciliation.

## Repeat

Use the live manual upload fixture with disposable SQL, scoped AWS credentials, a new upload library GUID, service and retrieval roles, Claude test key and the manual path. Set BLABBO_TEST_HELP_QUESTIONS to the absolute path of [cases.tsv](cases.tsv) and BLABBO_TEST_FOLLOWUP_OUTPUT to a new private JSONL file. Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~LiveKnowledgeFollowups`. Mode numbers 0, 1 and 2 represent widget, managed and host respectively. Keep raw transcripts private. Remove the disposable AWS index, objects, roles and SQL database afterwards.

## Phase 2.5 evidence selection

During Phase 2.5, expanded evidence was limited to pilot agents. It now applies by default to all published knowledge agents. Preview and direct library searches retain their prior passage limits.

Bedrock already returned up to ten results per library. Previously Blabbo kept five, trimmed each to 1,600 characters and then truncated the combined results at 6,000. The pilot now validates source identity before allocating a shared 18,000-character budget across up to ten passages. It alternates libraries in rank order, skips redundant text from the same source and redistributes unused space from short passages. Blabbo checks every included source again before releasing the answer. No additional search or model call is required.

The final pilot also asks for concise replies and allows up to 4,096 answer tokens within the agent and model limits. If the model runs out, Blabbo withholds partial text and explains the response limit. This does not raise the visitor's input limit.

### Repeat measurements

[Turn measurements for both runs](quality.csv) use the same cases, rubric and mode order as Phase 2. Each run used fresh disposable infrastructure with the same manual, private test document and Haiku 5.5. The expanded run kept the previous 1,536-token ceiling. The final run added concise response instructions and the higher ceiling. The first run returned one unavailable reply during host-owned replacement. Its stop reason was not recorded, so the cause is unconfirmed. The final run recorded an end_turn stop for every answer. Evidence character counts include separators added by the test meter.

| Measure | Phase 2 | Expanded | Final |
| --- | ---: | ---: | ---: |
| Widget follow-ups | 18/20 | 20/20 | 20/20 |
| Blabbo-managed follow-ups | 17/20 | 20/20 | 20/20 |
| Host-managed follow-ups | 16/20 | 19/20 | 20/20 |
| Openers | 29/30 | 30/30 | 30/30 |
| All answers passing | 80/90 | 89/90 | 90/90 |
| Full response median / p95 | 5.44 / 7.75 s | 6.18 / 8.24 s | 5.13 / 6.71 s |
| Follow-up median / p95 | 5.34 / 7.59 s | 6.28 / 8.27 s | 5.51 / 6.71 s |
| Claude calls | 147 | 147 | 147 |
| Uncached input / output | 235,148 / 75,053 | 548,500 / 88,076 | 569,108 / 65,082 |
| Cache reads / writes | 94,429 / 1,061 | 94,429 / 1,061 | 95,490 / 0 |
| Estimated model and retrieval cost | $0.1521 | $0.1900 | $0.1804 |

The final run recovered the nine previous follow-up misses and the one missed opener. All 90 replies cited the manual, with no private marker in the transcript. More context increased estimated spend to $2.005 per thousand turns, just above the $2 target. The same three-mode script repeats 30 questions. This measures regressions on one public manual and does not establish accuracy across unseen documents. Evaluate a holdout set before expanding the pilot.
