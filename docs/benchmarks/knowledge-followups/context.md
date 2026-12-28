# Contextual answer edits and public policies

December 28, 2026 UTC. These runs used the application in process with separate disposable SQL databases, private S3 prefixes, managed Bedrock indexes and live Claude Haiku 5.5. Commerce used a local MCP catalog with synthetic records. No production rollout or production traffic was involved.

## Existing conversations

The [fixed-budget run](selection.md) on `f305a7d` is the baseline. [Matched results](context-results.csv) use the same questions, ordering and [grading rules](long-conversations.md). The Inventory manual is unchanged. Blabbo used the generated manual with the public policies included. Each mode kept 42/42 correct cited answers. All 12 fresh-thread and private-source controls passed separately. A UI label such as “Allow visitors to use” counts as approval when the answer describes saving and publishing correctly.

The resolver now interprets subsequent turns even without an English reference word. Direct authenticated list references still bypass the model. The 126 regular questions used 35 more calls. Median latency increased by 0.46 seconds and estimated cost increased by 5.7%, from $2.25 to $2.38 per 1,000 questions. These observations include provider variability and changes to the indexed manual. The follow-up and opener rows partition the same questions as the mode rows. Controls are excluded from the totals.

| Mode or subset | Correct | Median seconds | p95 seconds | Estimated USD |
| --- | ---: | ---: | ---: | ---: |
| All cited questions | 126/126 → 126/126 | 5.54 → 6.00 | 8.09 → 8.27 | 0.28396 → 0.30029 |
| Widget | 42/42 → 42/42 | 5.71 → 6.09 | 8.05 → 8.47 | 0.09419 → 0.10061 |
| Blabbo-managed | 42/42 → 42/42 | 6.01 → 6.26 | 8.28 → 8.27 | 0.09521 → 0.10082 |
| Host-managed | 42/42 → 42/42 | 5.28 → 5.55 | 7.54 → 7.42 | 0.09456 → 0.09886 |
| Follow-up | 87/87 → 87/87 | 5.75 → 6.05 | 8.21 → 8.51 | 0.20147 → 0.21167 |
| Opener | 39/39 → 39/39 | 5.09 → 5.47 | 8.09 → 8.10 | 0.08249 → 0.08861 |
| Control | 12/12 → 12/12 | 1.07 → 1.74 | 5.03 → 5.35 | 0.01005 → 0.01146 |

| Mode or subset | Uncached input | Output | Cache reads | Cache writes | Model calls |
| --- | ---: | ---: | ---: | ---: | ---: |
| All cited questions | 1,049,732 → 1,156,041 | 102,828 → 114,421 | 130,882 → 134,043 | 2,111 → 1,050 | 189 → 224 |
| Widget | 351,278 → 392,019 | 32,751 → 37,671 | 42,220 → 44,331 | 2,111 → 1,050 | 63 → 75 |
| Blabbo-managed | 351,291 → 388,378 | 35,278 → 39,071 | 44,331 → 44,331 | 0 → 0 | 63 → 74 |
| Host-managed | 347,163 → 375,644 | 34,799 → 37,679 | 44,331 → 45,381 | 0 → 0 | 63 → 75 |
| Follow-up | 771,182 → 829,046 | 72,860 → 81,657 | 91,812 → 93,912 | 0 → 0 | 150 → 164 |
| Opener | 278,550 → 326,995 | 29,968 → 32,764 | 39,070 → 40,131 | 2,111 → 1,050 | 39 → 60 |
| Control | 37,986 → 44,934 | 2,405 → 1,802 | 5,283 → 6,333 | 0 → 0 | 11 → 12 |

## Privacy conversation and other answer edits

[Per-turn measurements](transformation-results.csv) cover the prior release on `16a0d81`, the intermediate test on `1b62739` and the final replay on `d32a25d`. The comparison tables use the first and last runs. The test requires correct cited content from the policy and compliance with the requested edit. A refusal from the old manual was appropriate given its missing policy text, but did not fulfill the task. The improvement combines new source content and conversation handling. This comparison cannot isolate their individual contributions.

The exact three questions were “Can you summarize the privacy policy?”, “In twice as many words” and “Summarize the privacy policy in twice as many words”. Each expansion is measured against the immediately preceding answer. Passing requires 1.6–2.4 times as many words, ignoring citation markers. Shortening must reduce word count. The remaining checks require retaining the operator-access and retention facts through Spanish translation and English bullets, and explaining restrictions and third-party charges from the terms.

| Mode | Original word counts | Final word counts | Final expansion ratios | Met length target |
| --- | --- | --- | --- | ---: |
| Widget | 96 → 115 → 150 | 185 → 417 → 238 | 2.25×, 0.57× | 1/2 |
| Blabbo-managed | 76 → 9 → 120 | 191 → 354 → 619 | 1.85×, 1.75× | 2/2 |
| Host-managed | 100 → 9 → 135 | 148 → 223 → 524 | 1.51×, 2.35× | 1/2 |

For these nine privacy turns alone, strict success rose from 0/9 to 7/9. Median latency rose from 5.07 to 15.22 seconds. Uncached input changed from 65,555 to 86,925 tokens and output from 8,438 to 29,743. Cache reads changed from 8,488 to 11,671 and writes from 1,061 to zero. Estimated cost rose from $0.01999 to $0.03268. The baseline included refusals, while the revised workflow generated substantially longer answers.

Originally both hosted modes returned the nine-word fallback on the fragment. The widget denied having an earlier answer. Adding only the full articles initially left later sections outside the retrieved passages. Repeating the policy title on interior headings improved coverage. The intermediate run still hit the response limit in host-managed mode on the third turn.

The final run resolved all six expansion requests to the privacy policy and delivered nine complete, cited answers. Two attempts reached 4,096 output tokens with native citations. The shorter retry recovered both but missed the requested size. In the widget the last response actually shrank. The fallback favors a complete answer and can incur another generation. These two cases took 26.99 and 23.66 seconds. Strict length control remains open.

| Mode or subset | Correct | Median seconds | p95 seconds | Estimated USD |
| --- | ---: | ---: | ---: | ---: |
| Widget | 0/8 → 7/8 | 5.36 → 5.85 | 8.45 → 26.99 | 0.01684 → 0.02189 |
| Blabbo-managed | 0/8 → 8/8 | 4.44 → 6.71 | 8.74 → 16.09 | 0.01641 → 0.02061 |
| Host-managed | 0/8 → 7/8 | 4.53 → 5.47 | 7.20 → 23.66 | 0.01655 → 0.02253 |
| All policy questions | 0/24 → 22/24 | 4.74 → 5.94 | 8.45 → 23.66 | 0.04980 → 0.06503 |

| Mode or subset | Uncached input | Output | Cache reads | Cache writes | Model calls |
| --- | ---: | ---: | ---: | ---: | ---: |
| Widget | 56,850 → 69,697 | 5,891 → 13,649 | 7,427 → 9,549 | 1,061 → 0 | 9 → 14 |
| Blabbo-managed | 56,072 → 62,442 | 5,438 → 12,556 | 8,488 → 8,488 | 0 → 0 | 9 → 13 |
| Host-managed | 56,093 → 68,755 | 5,708 → 15,128 | 8,488 → 9,549 | 0 → 0 | 9 → 14 |
| All policy questions | 169,015 → 200,894 | 17,037 → 41,333 | 24,403 → 27,586 | 1,061 → 0 | 27 → 41 |

## Extra checks

[Additional results](context-extra.csv) matched the previous scores on the four host-managed replays (16/16), repeated receiving questions (3/3), return checks (9/9) and mixed Commerce (18/18). All six stock lookups selected the correct variant after an intervening documentation question. Commerce median and p95 changed from 4.02 and 6.10 seconds to 4.03 and 6.91. Uncached input changed from 22,467 to 28,042 tokens and output from 7,117 to 8,028. Cached reads and writes remained 23,273 and 2,495. Calls went from 40 to 46 with 12 retrievals in both runs. Estimated cost increased from $0.01835 to $0.01936.

## Reproduction and limitations

Follow the [fixture setup](README.md#repeat) and [long conversation instructions](long-conversations.md). For Blabbo, set `BLABBO_TEST_HELP_PRODUCT=BlabboEmbedded` and keep `BLABBO_TEST_HELP_MANUAL` pointing to an existing manual file for preflight. The fixture reads the same embedded bytes as the public manual download. Append [the new questions](transformations.tsv) to the Blabbo TSV or use that file alone. For the baseline, use the old runtime and original manual without the embedded policies. Run [Commerce](replay.md#reproduction-and-measurement) separately.

The run column records the revision tested. Inventory and Commerce ran on `5303e3d`. Blabbo ran on `1b62739` after the policy section and word-count changes. The final edit-only adjustment on `d32a25d` was replayed on all 24 policy turns across the three modes. No other matched questions used answer edits. Mode 0 is widget, 1 is Blabbo-managed, 2 is host-managed. The CSVs omit chat text and credentials.

The tables use elapsed seconds including SQL and provider calls, nearest-rank p95 and the [same historical estimates](replay.md#reproduction-and-measurement) throughout. Per million tokens, allow $0.10 uncached input, $0.50 output, $0.01 cache read and $0.125 cache write, plus $0.001 per evidence search. Include resolver calls and retries. Exclude setup, ingestion, storage, SQL, other infrastructure, taxes and diagnostic runs. Estimates are for comparison only. Repeating questions on a small number of indexes does not predict accuracy or latency for arbitrary customer content.

On the final revision the SQL-backed suite passed 412 tests with 14 opt-in skips. The 260 unit and scoring checks overlap that count. The live fixtures above ran separately.
