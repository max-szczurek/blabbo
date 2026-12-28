# Release verification for contextual answers

Compare the [previous benchmark](ordinal.md) at `9a4bae8` with `743ad50`. The [matched results](release-results.csv) cover the same 208 turns. The [additional checks](release-extra.csv) cover 45 turns and are excluded from the comparison.

## What changed

A substantial opening answer without a native citation gets one more attempt. The retry keeps the first semantic hit and up to three other authorized excerpts ranked by distinct question terms. It rechecks the original source permissions, uses the new order to resolve citations, and never sends the unsupported answer back. A second uncited response is withheld. The manual now includes a short walkthrough of document approval and publication.

An intermediate build (`3db2baf`) exposed two issues during answer review. Two translations mixed English quotations into Spanish text. In one Blabbo-managed thread the resolver added the prior mobile platform to a new supplier-return question, leading to a wrong list and a wrong selection. The final build asks for direct citations on translated sentences and distinguishes a new named workflow from a follow-up within the old workflow.

## Why the previous run stopped

The previous disposable Blabbo library completed exactly 100 searches. Of the first 103 turns, three reset checks skipped search. The next attempt returned unavailable before a model call. Both the default deployment budget and the fixed library budget are 100 daily searches in that setup. The reservation in `KnowledgeLibraries` runs before the AWS call. The logs match local quota exhaustion and show no AWS retrieval error. They do not identify which reservation rejected the request.

Run the matched Blabbo cases by themselves. For the additional checks, use another disposable database **and** library for two crawl threads, the forced expansion retry and two copies of the visibility thread. Each thread runs in all three modes. A second library in the original database would still share the deployment budget. No production quotas changed.

## Results

The visitor-approval thread passed all nine matched turns and all 18 repeats with citations. The first question in each mode succeeded on the first attempt, so the deterministic unit tests provide the evidence for retry behavior. The crawl threads also passed all 27 turns including repeats. All 18 Commerce turns and 12 isolation controls passed.

All nine privacy turns were cited. The widget answers progressed from 156 to 337 to 710 words, Blabbo-managed from 153 to 346 to 675 and host-managed from 114 to 253 to 458. All six expansions fell within the existing 1.6–2.4× interval. Policy p95 rose from 16.06 to 26.85 seconds with three extra model attempts compared with one previously. The small sample and provider variability limit conclusions about latency.

All three Spanish translations passed, and all three supplier-return threads switched topics and selected the correct second option. The single failure was “Shorter” in Blabbo-managed history. It repeated details and grew from 115 to 138 words. Length requests remain approximate.

## Matched comparison

| Sample | Passed | Median seconds | p95 seconds | Estimated USD |
|---|---:|---:|---:|---:|
| All turns | 206/208 → 207/208 | 5.87 → 5.83 | 8.36 → 8.42 | 0.45147 → 0.45564 |
| All turns · widget | 63/64 → 64/64 | 6.12 → 6.15 | 8.66 → 8.42 | 0.13959 → 0.13777 |
| All turns · Blabbo-managed | 64/64 → 63/64 | 6.21 → 6.04 | 8.45 → 8.30 | 0.13786 → 0.14308 |
| All turns · host-managed | 79/80 → 80/80 | 5.45 → 5.34 | 7.50 → 8.12 | 0.17402 → 0.17478 |
| Crawl thread | 9/9 → 9/9 | 5.42 → 5.31 | 6.81 → 6.24 | 0.01926 → 0.01928 |
| Manual | 125/126 → 126/126 | 6.18 → 5.99 | 8.18 → 8.26 | 0.29821 → 0.29681 |
| Manual · widget | 41/42 → 42/42 | 6.26 → 6.37 | 8.36 → 8.38 | 0.10083 → 0.09967 |
| Manual · Blabbo-managed | 42/42 → 42/42 | 6.57 → 6.23 | 8.18 → 8.21 | 0.09970 → 0.09918 |
| Manual · host-managed | 42/42 → 42/42 | 5.55 → 5.56 | 7.41 → 7.79 | 0.09768 → 0.09796 |
| Policy suite | 23/24 → 23/24 | 6.54 → 6.52 | 16.06 → 26.85 | 0.06040 → 0.06579 |
| Policy suite · widget | 8/8 → 8/8 | 7.05 → 6.26 | 16.06 → 13.73 | 0.02003 → 0.01947 |
| Policy suite · Blabbo-managed | 8/8 → 7/8 | 6.04 → 7.23 | 15.16 → 27.87 | 0.01948 → 0.02475 |
| Policy suite · host-managed | 7/8 → 8/8 | 6.32 → 6.08 | 21.77 → 26.85 | 0.02089 → 0.02157 |
| Privacy thread | 8/9 → 9/9 | 11.68 → 10.57 | 21.77 → 27.87 | 0.02780 → 0.03247 |
| Doubles | 5/6 → 6/6 | 13.57 → 17.16 | 21.77 → 27.87 | 0.02139 → 0.02605 |
| Formatting | 12/12 → 11/12 | 6.04 → 6.34 | 8.26 → 7.97 | 0.02681 → 0.02751 |
| Terms | 3/3 → 3/3 | 4.05 → 3.85 | 4.63 → 4.44 | 0.00579 → 0.00581 |
| Isolation | 12/12 → 12/12 | 1.91 → 2.10 | 4.59 → 4.65 | 0.01166 → 0.01163 |
| Commerce | 18/18 → 18/18 | 4.35 → 4.93 | 5.62 → 6.23 | 0.01832 → 0.01840 |
| Commerce · widget | 6/6 → 6/6 | 3.45 → 3.48 | 5.62 → 6.23 | 0.00593 → 0.00592 |
| Commerce · Blabbo-managed | 6/6 → 6/6 | 4.77 → 5.61 | 5.24 → 6.22 | 0.00625 → 0.00635 |
| Commerce · host-managed | 6/6 → 6/6 | 4.37 → 4.93 | 4.98 → 5.31 | 0.00614 → 0.00613 |
| Host repeats | 16/16 → 16/16 | 5.38 → 5.20 | 7.10 → 9.72 | 0.03649 → 0.03649 |
| Receiving | 3/3 → 3/3 | 6.88 → 7.32 | 7.08 → 8.09 | 0.00679 → 0.00711 |
| Credits | 9/9 → 9/9 | 6.21 → 6.06 | 7.48 → 8.09 | 0.01959 → 0.01942 |
| Follow-ups | 87/87 → 87/87 | 6.25 → 6.13 | 8.18 → 8.30 | 0.20822 → 0.20895 |

## Token and call totals

| Sample | Uncached input | Output | Cache read | Cache write | Model calls | Searches |
|---|---:|---:|---:|---:|---:|---:|
| All turns | 1,655,157 → 1,675,793 | 174,413 → 179,084 | 217,474 → 220,646 | 4,606 → 2,495 | 370 → 370 | 196 → 196 |
| All turns · widget | 515,374 → 511,555 | 53,807 → 51,448 | 66,371 → 67,421 | 3,880 → 1,769 | 112 → 111 | 60 → 60 |
| All turns · Blabbo-managed | 507,801 → 525,607 | 52,653 → 59,490 | 66,258 → 68,380 | 726 → 726 | 114 → 116 | 60 → 60 |
| All turns · host-managed | 631,982 → 638,631 | 67,953 → 68,146 | 84,845 → 84,845 | 0 → 0 | 144 → 143 | 76 → 76 |
| Crawl thread | 72,331 → 71,560 | 5,867 → 6,049 | 9,549 → 9,549 | 0 → 0 | 12 → 12 | 9 → 9 |
| Manual | 1,162,550 → 1,164,485 | 108,983 → 106,054 | 133,004 → 132,993 | 1,050 → 0 | 224 → 224 | 126 → 126 |
| Manual · widget | 398,071 → 392,853 | 36,889 → 35,887 | 44,342 → 44,331 | 1,050 → 0 | 75 → 74 | 42 → 42 |
| Manual · Blabbo-managed | 389,497 → 390,213 | 36,611 → 35,427 | 44,331 → 44,331 | 0 → 0 | 75 → 75 | 42 → 42 |
| Manual · host-managed | 374,982 → 381,419 | 35,483 → 34,740 | 44,331 → 44,331 | 0 → 0 | 74 → 75 | 42 → 42 |
| Policy suite | 192,170 → 210,526 | 33,601 → 40,906 | 25,464 → 28,647 | 1,061 → 0 | 40 → 42 | 24 → 24 |
| Policy suite · widget | 62,731 → 63,599 | 11,106 → 10,057 | 7,427 → 8,488 | 1,061 → 0 | 13 → 13 | 8 → 8 |
| Policy suite · Blabbo-managed | 62,484 → 79,007 | 10,302 → 17,489 | 8,488 → 10,610 | 0 → 0 | 13 → 15 | 8 → 8 |
| Policy suite · host-managed | 66,955 → 67,920 | 12,193 → 13,360 | 9,549 → 9,549 | 0 → 0 | 14 → 14 | 8 → 8 |
| Privacy thread | 77,596 → 93,296 | 21,632 → 28,027 | 9,549 → 12,732 | 1,061 → 0 | 16 → 18 | 9 → 9 |
| Doubles | 57,084 → 72,982 | 19,215 → 25,314 | 7,427 → 9,549 | 0 → 0 | 13 → 15 | 6 → 6 |
| Formatting | 94,506 → 97,054 | 10,459 → 11,348 | 12,732 → 12,732 | 0 → 0 | 21 → 21 | 12 → 12 |
| Terms | 20,068 → 20,176 | 1,510 → 1,531 | 3,183 → 3,183 | 0 → 0 | 3 → 3 | 3 → 3 |
| Isolation | 45,389 → 45,906 | 2,120 → 1,958 | 6,333 → 6,333 | 0 → 0 | 12 → 12 | 6 → 6 |
| Commerce | 26,632 → 26,772 | 6,226 → 6,347 | 23,273 → 23,273 | 2,495 → 2,495 | 46 → 46 | 12 → 12 |
| Commerce · widget | 8,359 → 8,302 | 1,586 → 1,569 | 8,291 → 8,291 | 1,769 → 1,769 | 14 → 14 | 4 → 4 |
| Commerce · Blabbo-managed | 9,787 → 9,910 | 2,213 → 2,388 | 7,128 → 7,128 | 726 → 726 | 16 → 16 | 4 → 4 |
| Commerce · host-managed | 8,486 → 8,560 | 2,427 → 2,390 | 7,854 → 7,854 | 0 → 0 | 16 → 16 | 4 → 4 |
| Host repeats | 135,455 → 133,856 | 13,559 → 13,868 | 16,800 → 16,800 | 0 → 0 | 30 → 28 | 16 → 16 |
| Receiving | 20,452 → 21,031 | 3,436 → 3,951 | 3,150 → 3,150 | 0 → 0 | 3 → 3 | 3 → 3 |
| Credits | 72,509 → 73,217 | 6,488 → 6,000 | 9,450 → 9,450 | 0 → 0 | 15 → 15 | 9 → 9 |
| Follow-ups | 822,901 → 831,381 | 76,021 → 75,784 | 91,812 → 91,812 | 0 → 0 | 163 → 164 | 87 → 87 |

## Reproduction and interpretation

Follow the [matched methodology](ordinal.md#reproduction-and-scoring) with the updated embedded manual, Inventory manual and synthetic Commerce MCP fixture. Move the forced retry row to the additional fixture described above, after the crawl repeats, then copy the visibility questions as `visibility-repeat0` and `visibility-repeat1`. The application ran in process with disposable SQL, S3, live managed Bedrock and Claude Haiku 5.5. Modes 0, 1 and 2 denote widget, Blabbo-managed and host-managed history. Topic groups overlap. The same historical rates exclude ingestion, storage, SQL and other infrastructure. These are estimates for matched turns only.

The SQL-backed suite passed 426 tests and skipped 14 opt-in checks. The 274 passing focused checks overlap that count. The live benchmarks ran separately.
