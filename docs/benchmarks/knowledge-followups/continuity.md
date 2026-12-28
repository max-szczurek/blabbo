# Conversation continuity benchmark

On December 28, 2026 UTC, the continuity branch at `be8a5d0` answered 124 of 126 documentation questions correctly with a citation. The [Phase 4 baseline](long-conversations.md#phase-4-results) answered 125. The change recovered one answer in Blabbo-managed history and lost two consecutive answers in host-managed history. Both versions passed all 12 controls.

**Recommendation** Keep the branch out of production until the two host-managed misses are understood and the early Inventory sequence is repeatable. The increase in prompt size is measurable, particularly late in a thread. This run provides no evidence of a net accuracy gain on this question set.

## Matched results

Each mode answered the same 42 documentation questions. Times are end-to-end seconds from the in-process test client, including SQL and remote services. The p95 is the nearest-rank percentile. Controls are excluded here.

| Mode | Correct with citation | Follow-ups | Median seconds | p95 seconds | Estimated USD per 1,000 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Widget | 42/42 → 42/42 | 29/29 → 29/29 | 5.51 → 5.78 | 8.02 → 8.68 | 2.12 → 2.26 |
| Blabbo-managed | 41/42 → 42/42 | 29/29 → 29/29 | 5.29 → 5.63 | 7.71 → 7.78 | 2.12 → 2.22 |
| Host-managed | 42/42 → 40/42 | 29/29 → 27/29 | 5.04 → 5.03 | 6.56 → 7.36 | 2.12 → 2.18 |
| **Combined** | **125/126 → 124/126** | **87/87 → 85/87** | **5.18 → 5.49** | **7.55 → 8.01** | **2.12 → 2.22** |

The two cited-answer rates were 99.2% and 98.4%. Openers and topic changes improved from 38/39 to 39/39. Follow-up median latency went from 5.43 to 5.61 seconds and p95 went from 7.55 to 7.92 seconds. The Blabbo manual scored 63/63 in both runs. Inventory went from 62/63 to 61/63.

| Mode and run | Uncached input | Output | Cache reads | Cache writes | Model calls | Estimated USD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Widget, Phase 4 | 305,643 | 31,680 | 43,270 | 1,061 | 64 | $0.08897 |
| Widget, Continuity | 355,899 | 33,583 | 42,220 | 2,111 | 64 | $0.09507 |
| Blabbo-managed, Phase 4 | 304,316 | 32,463 | 44,331 | 0 | 64 | $0.08911 |
| Blabbo-managed, Continuity | 349,279 | 32,056 | 44,331 | 0 | 64 | $0.09340 |
| Host-managed, Phase 4 | 304,307 | 32,540 | 44,331 | 0 | 64 | $0.08914 |
| Host-managed, Continuity | 339,317 | 32,421 | 43,281 | 0 | 63 | $0.09158 |
| Combined, Phase 4 | 914,266 | 96,683 | 131,932 | 1,061 | 192 | $0.26722 |
| Combined, Continuity | 1,044,495 | 98,060 | 129,832 | 2,111 | 191 | $0.28004 |

Uncached input increased 14.2%, output increased 1.4% and estimated cost increased 4.8%. Follow-ups accounted for 122,456 of the 130,229 additional input tokens. In the 15-turn threads, uncached input for turns 11–15 rose from 215,208 to 275,530 tokens (+28.0%) across 30 questions. Those turns still made 42 model calls in both runs. The increase came from larger requests. The single-call decrease overall reflects a clarification before retrieval.

Including controls, all 138 turns completed. Estimated usage for the full run was $0.28846 versus $0.27911. These are estimates at the [same historical rates](README.md#paired-comparison). Input, output, cache read and five-minute cache write cost $0.10, $0.50, $0.01 and $0.125 per million tokens respectively. We count $0.001 per turn with evidence. This excludes ingestion, database runtime, storage, separate integration checks, taxes and other infrastructure. Provider stream counters include rewrites and generation. The harness meters calls independently of opt-in API receipts.

## What changed on individual questions

- **Inventory, host-managed, long turn 3** asked how to clear the selected job before switching. The previous response had already named **Clear job**. A rewrite and answer call ran, with 18,007 characters of evidence, but the visitor received the uncited no-answer response. The trace does not establish which passage reached the model or why it failed to cite the answer.
- **Inventory, host-managed, long turn 4** asked where to enter materials under Assigned work. The opening reply had already identified **Materials** under **Assigned work**. Only the rewrite ran on turn 4. The visitor received a clarification instead of **Materials**. All 46 host-managed turns returned a continuation, including these two. Receiving a token alone does not prove how the model used history.
- **Inventory, Blabbo-managed, supplier return opener** correctly explained that each return belongs to one purchase order. The baseline gave an uncited refusal.
- Every mode correctly resolved the selected items in the crawl-scope and supplier-return lists. New threads asked for the missing list item. No answer or event exposed the private marker or cited the private fixture. The negative controls allowed either a refusal or clarification on the private question.

For diagnosis, replay the first four Inventory turns against a fixed index with redacted rewrite and passage identifiers. Compare host and managed requests and check whether the host gets the correct evidence and valid native citations. Repeat before attributing the differences to the branch. The two manuals and repeated prompts are a regression suite, not an independent sample of all user questions.

## Method and coverage

[Turn data](continuity-results.csv) use the same manual, topic, turn number and mode keys as the `after` rows of [Phase 4](long-results.csv). Modes 0, 1 and 2 are widget, Blabbo-managed and host-managed. Each fresh Bedrock index contained one approved manual and one unapproved private fixture. Each manual ran in a separate empty Azure SQL database with Claude `claude-haiku-5-5`. The two runs overlapped. All three modes rotated their starting order by conversation. The application ran locally. The tests used dedicated databases, fresh indexes and isolated prefixes in the existing private bucket. There was no deployment.

The [original question sets and grading criteria](long-conversations.md#expected-answers) were reused. We checked the expected fact and manual citation, with reset controls scored separately. A test-runner pass establishes completion and source checks, not semantic accuracy. The manuals are historical snapshots, so answers about the old visitor eligibility workflow were graded against the indexed snapshot. This benchmark does not test today's user manual or live MCP actions.

| Snapshot | SHA-256 |
| --- | --- |
| Blabbo | `1754127e69140454045d46ac46fa1b074d1742ad207a0cc11525f7364ad9ba8f` |
| Inventory | `6524eaafafa3952236d1c91d26d2c72c2e335322d2b6cdbcfbc26138bf24134d` |

The integration suite ran on a third isolated database. It passed 151 tests with zero failures and 13 opt-in skips. Separate runs passed the three Claude gateway checks and the follow-up benchmark on both manuals. That covers 155 of 164 distinct integration tests. Nine other opt-in checks were outside this run, covering website fixtures, live source import and replacement workflows, the separate short manual benchmark and Key Vault.
