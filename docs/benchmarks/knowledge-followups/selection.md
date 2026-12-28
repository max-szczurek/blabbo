# Evidence selection under a fixed budget

The December 28, 2026 UTC run on `f305a7d` scored **126/126 cited manual answers**, up from [122/126](replay.md). The four recovered answers were mobile purchase-order receiving in all three modes and reversing a supplier return after a vendor credit in Blabbo-managed history. Follow-ups scored 87/87, up from 86/87. The reset and private-source controls held at 12/12.

## Matched comparison

Same manual snapshots, [questions and rubric](long-conversations.md), model (`claude-haiku-5-5`) and modes as the [previous results](replay-results.csv). The [new results](selection-results.csv) include the controls, which are excluded from the tables. A pass requires both the expected answer and a citation. Timing includes SQL and provider calls. Median and nearest-rank p95 are seconds.

| Mode | Correct with citation | Median | p95 | Estimated USD per 1,000 |
| --- | ---: | ---: | ---: | ---: |
| Widget | 41/42 → 42/42 | 5.75 → 5.71 | 8.38 → 8.05 | 2.26 → 2.24 |
| Blabbo-managed | 40/42 → 42/42 | 5.61 → 6.01 | 9.41 → 8.28 | 2.27 → 2.27 |
| Host-managed | 41/42 → 42/42 | 5.17 → 5.28 | 8.01 → 7.54 | 2.25 → 2.25 |
| **All modes** | **122/126 → 126/126** | **5.54 → 5.54** | **8.44 → 8.09** | **2.26 → 2.25** |

| Mode | Uncached input | Output | Cache read | Cache write | Model calls | Estimated USD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Widget | 358,741 → 351,278 | 33,216 → 32,751 | 44,320 → 42,220 | 1,061 → 2,111 | 64 → 63 | 0.09506 → 0.09419 |
| Blabbo-managed | 356,136 → 351,291 | 34,741 → 35,278 | 45,381 → 44,331 | 0 → 0 | 64 → 63 | 0.09544 → 0.09521 |
| Host-managed | 343,162 → 347,163 | 35,597 → 34,799 | 44,331 → 44,331 | 0 → 0 | 63 → 63 | 0.09456 → 0.09456 |
| **All modes** | **1,058,039 → 1,049,732** | **103,554 → 102,828** | **134,032 → 130,882** | **1,061 → 2,111** | **191 → 189** | **0.28505 → 0.28396** |

Uncached input fell 0.8% overall and rose 1.2% for host-managed history. The evidence cap is 18,000 text characters shared across ten passages, not a fixed number of tokenizer units. The meter also counts separators when reporting evidence length. Model output limits, retrieval count limits and the number of retries are unchanged. Follow-up median latency rose from 5.59 to 5.75 seconds while p95 fell from 8.94 to 8.21. The sample is too small to infer a durable latency improvement.

## What the evidence shows

* **Receiving.** Search still requests up to 20 candidates per library. After source validation, interleaving and deduplication, the first eight retain their positions. Two remaining slots favor distinct query terms and adjacent abbreviated labels. For example, “receive a purchase order” can match “Receive PO”. Ties retain provider order. A fresh scoped search returned the mobile steps at rank 11. The passage fingerprint matched position nine in the host-managed request. All modes cited the correct line, destination and confirmation workflow.
* **Reversal.** An uncited dependent answer can retry once with only the first four selected excerpts, with citation indexes relative to that subset. Authorization still covers every original dependency. The original question, resolved interpretation and a request to cite the governing rule accompany the retry. No new search, tool execution or prior response is supplied. All three matched answers cited the rule on their first attempt. Scripted tests cover the smaller retry, repeated failure and withdrawal during generation. These live results alone cannot establish how often a retry will recover an answer.

## Additional checks outside the matched totals

The [extra results](selection-extra.csv) include four host-managed replays of the first four Inventory questions (16/16, matching the previous run). For a separate check, append two rows after the host replays in the Inventory TSV. Use the fifth long question alone as `receiving-repeat` and the three return questions as `credit-repeat`. Each row starts a fresh conversation in each mode on the same test index. All 3 receiving answers and all 9 return answers passed, including 3 first-attempt cited answers to the final credit question. These are repeat conversations on one index, so they do not measure how rankings vary across new indexes.

## Mixed Commerce

The [same two catalog orders](replay.md#commerce) passed 18/18 again. All six stock lookups used the correct second SKU and size after a cited policy answer. Median latency changed from 4.04 to 4.02 seconds and p95 from 6.69 to 6.10. Uncached input was 22,456 → 22,467, output 7,466 → 7,117, cache reads 25,768 → 23,273 and writes 0 → 2,495. Both runs made 40 provider calls and 12 retrievals. Estimated cost changed from $0.01824 to $0.01835.

Use the [same historical rates and fixture setup](replay.md#reproduction-and-measurement). Costs exclude ingestion, SQL, storage, diagnostic probes, taxes and other infrastructure. Each live fixture used separate disposable SQL and Bedrock resources. The full SQL-backed run passed 404 tests with 14 opt-in skips. The manual and Commerce fixtures ran separately. The 253 passing unit and scoring checks overlap the suite.
