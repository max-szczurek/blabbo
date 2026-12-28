# Inventory follow-ups and mixed Commerce conversations

On December 28, 2026 UTC, the two previously missed host-managed Inventory questions both passed. **Follow-up accuracy rose by one answer while overall manual accuracy fell by two.** Keep the changes local pending investigation of mobile receiving and supplier returns.

## Matched manual comparison

The [prior run](continuity.md) used `be8a5d0`. The rerun used the documentation changes in `d8785de`. The two required-knowledge runs started before the optional-tool and tool-history edits. Neither edit runs in the required documentation path used by this fixture. Both runs used the same manual files, [questions and grading rules](long-conversations.md), Haiku model ID and three history modes. Every documentation pass requires both the correct facts and a manual citation. Controls are separate.

| Mode | Correct / 42 | Follow-ups / 29 | Median seconds | p95 seconds | Estimated USD per 1,000 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Widget | 42 → 41 | 29 → 29 | 5.78 → 5.75 | 8.68 → 8.38 | 2.26 → 2.26 |
| Blabbo-managed | 42 → 40 | 29 → 28 | 5.63 → 5.61 | 7.78 → 9.41 | 2.22 → 2.27 |
| Host-managed | 40 → 41 | 27 → 29 | 5.03 → 5.17 | 7.36 → 8.01 | 2.18 → 2.25 |
| **All modes** | **124/126 → 122/126** | **85/87 → 86/87** | **5.49 → 5.54** | **8.01 → 8.44** | **2.22 → 2.26** |

| Mode | Uncached input | Output | Cache read | Cache write | Model calls | Estimated USD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Widget | 355,899 → 358,741 | 33,583 → 33,216 | 42,220 → 44,320 | 2,111 → 1,061 | 64 → 64 | 0.09507 → 0.09506 |
| Blabbo-managed | 349,279 → 356,136 | 32,056 → 34,741 | 44,331 → 45,381 | 0 → 0 | 64 → 64 | 0.09340 → 0.09544 |
| Host-managed | 339,317 → 343,162 | 32,421 → 35,597 | 43,281 → 44,331 | 0 → 0 | 63 → 63 | 0.09158 → 0.09456 |
| **All modes** | **1,044,495 → 1,058,039** | **98,060 → 103,554** | **129,832 → 134,032** | **2,111 → 1,061** | **191 → 191** | **0.28004 → 0.28505** |

Blabbo scored 63/63 both times. Inventory fell from 61/63 to 59/63. Both runs passed all 12 thread-reset and private-source controls. Including controls, estimated usage rose from $0.28846 to $0.29695. See [matched rows](replay-results.csv) and [previous rows](continuity-results.csv).

### Why four answers failed

* **Mobile receiving, all modes, long turn 5.** All three cited the manual while incorrectly denying the mobile workflow. A separate read-only replay against the same disposable index found the Receive PO steps at rank 11 of 18. The runtime takes up to ten passages after filtering and deduplication. Adding “PO” to the search moved the steps to rank 3. This is consistent with sensitivity to the cutoff [seen before](long-conversations.md#what-changed). Replay ranks can vary. This standalone question skipped rewriting. Next, evaluate passage selection with a fixed evidence budget across multiple fresh indexes.
* **Vendor credit, Blabbo-managed, return turn 3.** The search rewrite retained the credit and reversal question. Neither attempt produced a native citation, so the visitor received a refusal. The widget recovered on its second attempt. Host-managed answered on the first attempt. No extra retrieval ran for these retries. Check passage coverage and citation behavior separately before increasing the retry budget.

## Focused Inventory replay

The previous host-managed log showed an uncited fallback on “How do I clear it before switching jobs?” and clarification before retrieval on the fully specified question about Assigned work. It cannot establish the exact cause. A resolved dependent answer with no usable citation can now retry once without previous replies, using the same revalidated excerpts. A long standalone workflow change can skip the rewrite when “instead” is the only cue. See [routing and safety checks](../../conversation-continuity.md#follow-up-and-tool-routing).

Four fresh threads per build replayed the first four Inventory turns in host-managed mode. Both builds scored 16/16, including **8/8 on the two target questions**. These fresh pre-fix runs did not reproduce the original failures. The new run saved one rewrite per thread. Across the eight target turns median latency went from 5.38 to 4.59 seconds, p95 from 6.46 to 6.42, model calls from 16 to 12, uncached input from 68,750 to 61,458, output from 6,726 to 5,674 and estimated cost from $0.01832 to $0.01707. Scripted tests exercise the clarification, uncited reply, repeated abstention and mid-retry withdrawal paths deterministically.

## Commerce

The live fixture uses real Claude, private S3 ingestion, managed Bedrock retrieval, and authenticated MCP over HTTP to a local read-only synthetic shop. No customer shop or orders are involved. It publishes only the policy and keeps the private control unapproved. Each conversation starts fresh. Two catalog orders in each mode force the correct second item to change.

1. “Show me red dresses under $100.” Require one search with the correct color and budget and the ordered SKUs.
2. “What's your return policy?” Require a cited 27-day policy with no tool invocation.
3. “Can I get the second one in medium?” Require exactly one stock lookup for the selected SKU and size and the matching SKU and quantity in the reply. Each order has a different answer, R52 with 7 or R83 with 11. Reject references to internal history markers and spurious corrections of the policy answer.

Baseline hosted planners requested a live lookup even when documentation was unnecessary. The documentation path then suppressed uncited catalog replies. In the widget, a policy bullet list displaced the earlier products. The intermediate build routed live lookups through ordinary execution and asked for incidental policies in prose. All six stock lookups were correct, but four replies also apologized for an internal redaction marker. The final build describes the turn as handled separately while keeping restricted content out of tool history. We applied the stricter scoring rule retrospectively to the earlier transcripts.

| Build | Widget | Blabbo-managed | Host-managed | Total | Median / p95 seconds | Uncached input / output | Calls | Retrievals | Estimated USD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Baseline, `be8a5d0` | 4/6 | 2/6 | 2/6 | 8/18 | 3.85 / 6.92 | 16,909 / 6,953 | 28 | 15 | 0.02055 |
| Intermediate routing | 4/6 | 4/6 | 6/6 | 14/18 | 3.83 / 5.94 | 19,768 / 7,502 | 40 | 12 | 0.01827 |
| History note, `d8785de` | 3/6 | 4/6 | 6/6 | 13/18 | 4.02 / 6.75 | 20,132 / 7,626 | 37 | 13 | 0.01935 |
| Final, `38eeb64` | 6/6 | 6/6 | 6/6 | 18/18 | 4.04 / 6.69 | 22,456 / 7,466 | 40 | 12 | 0.01824 |

Changing the note alone still produced three spurious corrections. One widget search also failed, leaving no list to select from. The final build prioritizes routing over refusal instructions for optional live requests and tells the ordinary managed model to answer the current request. All six final conversations retrieved and cited the policy without a tool call, then used the correct stock lookup once. No history apologies appeared. One widget answer also suggested adding the item to a cart. The test shop has no checkout, so that advice is unverified. No purchase was attempted.

The baseline made fewer model calls in part because it failed to reach stock lookup. The final build saved three retrievals, which more than offset the extra generation cost under the historical pricing assumptions. Each build ran only two conversations per mode. The small sample, fresh indexes, cache reuse and varying provider responses limit conclusions about reliability and latency. The Commerce p95 is the slowest of 18 turns.

## Reproduction and measurement

Use the [live fixture setup](README.md#repeat) with separate, empty databases and test indexes. Run the matched manuals with the original long TSVs. For the focused comparison, repeat the first four questions from the Inventory long thread on four lines named `host-replay0` through `host-replay3`. The `host-` prefix selects only host-managed history. These extra rows are excluded from the matched totals.

For Commerce, use a fresh upload fixture, set `BLABBO_TEST_HELP_PRODUCT=Commerce` and choose a new private `BLABBO_TEST_FOLLOWUP_OUTPUT` path. Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~LiveMixedCommerce`. The policy, questions and catalog are built in. The fixture needs a loopback listener on a random port. Its outbound policy is test-only. The test collects all completed turns before asserting the score. Review the full transcripts privately for unscored claims.

[Commerce and focused results](mixed-and-focused.csv) include the synthetic call arguments and the number of searches per turn. The baseline uses the original runtime with benchmark instrumentation. The intermediate row used the revised routing before the new redaction note. The label `d8785de-docs` identifies the required-knowledge path described above. Mode 0 is widget, 1 is Blabbo-managed and 2 is host-managed.

Times include the app, SQL and providers, excluding fixture setup. Percentiles use nearest rank. All runs used `claude-haiku-5-5`. Apply the [previous historical rates](continuity.md#matched-results) to every model attempt, including rewrites and retries. Per million tokens the estimate uses $0.10 uncached input, $0.50 output, $0.01 cache read and $0.125 cache write. Add $0.001 per evidence-bearing retrieval. For Commerce, count retrievals even if the final request goes to the ordinary loop. The totals agree with the retrieval logs. The estimates exclude setup, diagnostic replays, ingestion, storage, SQL, unrelated tests and taxes.

The full SQL-backed suite on `d8785de` passed 402 tests with 14 opt-in skips. On `38eeb64`, the unit and scoring run passed 251 tests and the targeted SQL and continuity run passed 30 with one opt-in skip. Counts overlap. Separate live runs covered both manuals, Commerce and three Claude gateway checks. Nine unrelated opt-in tests remained outside this comparison.
