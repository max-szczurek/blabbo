# Catalog follow-ups and website crawl citations

This run compares the [previous full benchmark](length.md) on `e65a1b1` with `9a4bae8`. The earlier focused replay on `8109a1c` is useful for diagnosing the catalog disclaimer and is excluded from the baseline totals. See [matched per-turn results](ordinal-results.csv) and [separate recovery and repeat checks](ordinal-extra.csv). All three modes used an in-process Blabbo server with live Claude Haiku 5.5 and managed Bedrock, disposable SQL databases and private S3 storage. Commerce used a synthetic catalog over local MCP HTTP transport.

## What changed

When a visitor selects an item from an ordinary list, the tool loop previously saw an intervening policy question paired with a redaction note. The model sometimes tried to answer the old question again. The tool loop now omits protected exchanges together for these selections. It still sees the original list, ordinary tool calls and results, and the current request. The visible transcript is unchanged. Other follow-ups retain the earlier history behavior.

When a visitor selects a documentation item, Blabbo authenticates the list and checks its source versions. Previously an uncited answer for this case could not use the usual focused retry. Blabbo now allows one tool-free retry with up to four already-authorized excerpts, preferring matches to the selected label. It checks all original dependencies, even when the retry uses a subset. It does not send the failed answer to Claude. A second unsupported answer still yields the normal fallback.

## Live checks

Both catalog orders passed in all three modes. The policy question had to answer from the cited policy. The next request had to look up the second item in medium and report the correct SKU and quantity without repeating the policy or mentioning hidden history. All six calls selected R52 with seven units or R83 with eleven units as appropriate. The previous matched run missed one policy answer. The prior focused replay missed one stock answer because it appended a disclaimer after reporting the correct quantity.

The original three-turn website crawl thread passed in all modes. The final follow-up correctly described **This page only** as indexing just the supplied seed page. All three final selections returned native citations on the first attempt. The scripted tests also force a missing citation and check successful recovery and abstention when the second attempt fails.

After the matched run and forced recovery row completed, the test reported unavailable retrieval on the second request of an extra crawl thread. The cause was not established. That fixture failed its availability assertion. The two interrupted attempts are excluded. A separate fresh fixture ran both full extra threads, passing 18/18 with citations, for 27/27 completed crawl checks including the original matched cases.

The two misses in the matched questions were outside the two target scenarios.

- The widget withheld its answer to “How do I make an uploaded knowledge document available to visitors?” after two generations returned no usable citation. Both hosted modes answered with citations.
- The second host-managed privacy expansion returned 354 words after 231 words, or 1.53×. All nine privacy answers cited the manual, but this one fell below the unchanged 1.6–2.4× acceptance range. The other five expansions passed. Translations and format changes were checked across the three modes.

The extra recovery row deliberately capped the first generation of the final edit at 128 tokens. All three modes exhausted the test cap and recovered with a cited expansion in range. Retry generation took 8.27 seconds on widget, 13.16 on Blabbo-managed and 9.58 on host-managed. Keep these times separate from ordinary latency because the initial attempts were shortened deliberately.

## Matched comparison

| Sample | Passed | Median seconds | p95 seconds | Estimated USD |
|---|---:|---:|---:|---:|
| All turns | 203/208 → 206/208 | 5.95 → 5.87 | 9.42 → 8.36 | 0.44448 → 0.45147 |
| All turns · widget | 64/64 → 63/64 | 6.46 → 6.12 | 9.42 → 8.66 | 0.13874 → 0.13959 |
| All turns · Blabbo-managed | 62/64 → 64/64 | 6.11 → 6.21 | 9.25 → 8.45 | 0.13706 → 0.13786 |
| All turns · host-managed | 77/80 → 79/80 | 5.34 → 5.45 | 8.81 → 7.50 | 0.16868 → 0.17402 |
| Crawl thread | 8/9 → 9/9 | 5.48 → 5.42 | 7.20 → 6.81 | 0.01926 → 0.01926 |
| Manual | 123/126 → 125/126 | 6.18 → 6.18 | 8.81 → 8.18 | 0.29328 → 0.29821 |
| Manual · widget | 42/42 → 41/42 | 6.77 → 6.26 | 8.85 → 8.36 | 0.10014 → 0.10083 |
| Manual · Blabbo-managed | 41/42 → 42/42 | 6.17 → 6.57 | 8.34 → 8.18 | 0.09670 → 0.09970 |
| Manual · host-managed | 40/42 → 42/42 | 5.52 → 5.55 | 8.81 → 7.41 | 0.09644 → 0.09768 |
| Policy suite | 24/24 → 23/24 | 7.18 → 6.54 | 14.60 → 16.06 | 0.06069 → 0.06040 |
| Policy suite · widget | 8/8 → 8/8 | 7.03 → 7.05 | 12.69 → 16.06 | 0.01960 → 0.02003 |
| Policy suite · Blabbo-managed | 8/8 → 8/8 | 7.75 → 6.04 | 29.34 → 15.16 | 0.02228 → 0.01948 |
| Policy suite · host-managed | 8/8 → 7/8 | 7.05 → 6.32 | 12.15 → 21.77 | 0.01880 → 0.02089 |
| Privacy thread | 9/9 → 8/9 | 11.36 → 11.68 | 29.34 → 21.77 | 0.02818 → 0.02780 |
| Doubles | 6/6 → 5/6 | 12.42 → 13.57 | 29.34 → 21.77 | 0.02194 → 0.02139 |
| Formatting | 12/12 → 12/12 | 7.14 → 6.04 | 9.25 → 8.26 | 0.02677 → 0.02681 |
| Terms | 3/3 → 3/3 | 4.31 → 4.05 | 4.70 → 4.63 | 0.00574 → 0.00579 |
| Isolation | 12/12 → 12/12 | 1.73 → 1.91 | 6.74 → 4.59 | 0.01175 → 0.01166 |
| Commerce | 17/18 → 18/18 | 3.59 → 4.35 | 5.72 → 5.62 | 0.01748 → 0.01832 |
| Commerce · widget | 6/6 → 6/6 | 3.37 → 3.45 | 5.72 → 5.62 | 0.00613 → 0.00593 |
| Commerce · Blabbo-managed | 5/6 → 6/6 | 3.94 → 4.77 | 5.66 → 5.24 | 0.00517 → 0.00625 |
| Commerce · host-managed | 6/6 → 6/6 | 3.83 → 4.37 | 4.93 → 4.98 | 0.00618 → 0.00614 |
| Host repeats | 15/16 → 16/16 | 5.23 → 5.38 | 9.82 → 7.10 | 0.03429 → 0.03649 |
| Receiving | 3/3 → 3/3 | 7.70 → 6.88 | 8.57 → 7.08 | 0.00726 → 0.00679 |
| Credits | 9/9 → 9/9 | 6.32 → 6.21 | 7.59 → 7.48 | 0.01975 → 0.01959 |
| Follow-ups | 84/87 → 87/87 | 6.17 → 6.25 | 8.85 → 8.18 | 0.20379 → 0.20822 |

## Token and call totals

| Sample | Uncached input | Output | Cache read | Cache write | Model calls | Searches |
|---|---:|---:|---:|---:|---:|---:|
| All turns | 1,631,948 → 1,655,157 | 173,403 → 174,413 | 214,340 → 217,474 | 3,545 → 4,606 | 362 → 370 | 192 → 196 |
| All turns · widget | 507,981 → 515,374 | 53,853 → 53,807 | 66,371 → 66,371 | 2,819 → 3,880 | 111 → 112 | 60 → 60 |
| All turns · Blabbo-managed | 500,921 → 507,801 | 56,456 → 52,653 | 65,246 → 66,258 | 726 → 726 | 111 → 114 | 58 → 60 |
| All turns · host-managed | 623,046 → 631,982 | 63,094 → 67,953 | 82,723 → 84,845 | 0 → 0 | 140 → 144 | 74 → 76 |
| Crawl thread | 71,790 → 72,331 | 5,970 → 5,867 | 9,549 → 9,549 | 0 → 0 | 12 → 12 | 9 → 9 |
| Manual | 1,145,029 → 1,162,550 | 106,683 → 108,983 | 130,882 → 133,004 | 1,050 → 1,050 | 221 → 224 | 124 → 126 |
| Manual · widget | 389,398 → 398,071 | 37,282 → 36,889 | 43,281 → 44,342 | 1,050 → 1,050 | 74 → 75 | 42 → 42 |
| Manual · Blabbo-managed | 375,933 → 389,497 | 35,350 → 36,611 | 43,281 → 44,331 | 0 → 0 | 73 → 75 | 41 → 42 |
| Manual · host-managed | 379,698 → 374,982 | 34,051 → 35,483 | 44,320 → 44,331 | 0 → 0 | 74 → 74 | 41 → 42 |
| Policy suite | 194,542 → 192,170 | 33,936 → 33,601 | 26,525 → 25,464 | 0 → 1,061 | 40 → 40 | 24 → 24 |
| Policy suite · widget | 62,775 → 62,731 | 10,477 → 11,106 | 8,488 → 7,427 | 0 → 1,061 | 13 → 13 | 8 → 8 |
| Policy suite · Blabbo-managed | 69,720 → 62,484 | 14,433 → 10,302 | 9,549 → 8,488 | 0 → 0 | 14 → 13 | 8 → 8 |
| Policy suite · host-managed | 62,047 → 66,955 | 9,026 → 12,193 | 8,488 → 9,549 | 0 → 0 | 13 → 14 | 8 → 8 |
| Privacy thread | 79,894 → 77,596 | 22,165 → 21,632 | 10,610 → 9,549 | 0 → 1,061 | 16 → 16 | 9 → 9 |
| Doubles | 59,649 → 57,084 | 19,799 → 19,215 | 7,427 → 7,427 | 0 → 0 | 13 → 13 | 6 → 6 |
| Formatting | 94,628 → 94,506 | 10,360 → 10,459 | 12,732 → 12,732 | 0 → 0 | 21 → 21 | 12 → 12 |
| Terms | 20,020 → 20,068 | 1,411 → 1,510 | 3,183 → 3,183 | 0 → 0 | 3 → 3 | 3 → 3 |
| Isolation | 46,773 → 45,389 | 2,010 → 2,120 | 6,333 → 6,333 | 0 → 0 | 12 → 12 | 6 → 6 |
| Commerce | 26,268 → 26,632 | 6,628 → 6,226 | 22,250 → 23,273 | 2,495 → 2,495 | 44 → 46 | 11 → 12 |
| Commerce · widget | 8,705 → 8,359 | 1,908 → 1,586 | 8,291 → 8,291 | 1,769 → 1,769 | 14 → 14 | 4 → 4 |
| Commerce · Blabbo-managed | 8,493 → 9,787 | 2,329 → 2,213 | 6,105 → 7,128 | 726 → 726 | 14 → 16 | 3 → 4 |
| Commerce · host-managed | 9,070 → 8,486 | 2,391 → 2,427 | 7,854 → 7,854 | 0 → 0 | 16 → 16 | 4 → 4 |
| Host repeats | 125,261 → 135,455 | 13,205 → 13,559 | 15,750 → 16,800 | 0 → 0 | 27 → 30 | 15 → 16 |
| Receiving | 20,953 → 20,452 | 4,258 → 3,436 | 3,150 → 3,150 | 0 → 0 | 3 → 3 | 3 → 3 |
| Credits | 73,122 → 72,509 | 6,683 → 6,488 | 9,450 → 9,450 | 0 → 0 | 15 → 15 | 9 → 9 |
| Follow-ups | 809,071 → 822,901 | 73,950 → 76,021 | 90,751 → 91,812 | 0 → 0 | 161 → 163 | 85 → 87 |

## Reproduction and scoring

Use the [live setup](README.md#repeat) and [previous matched methodology](length.md#reproduce-and-interpret). Use the same two manuals and prompts as the previous run. Append two rows named `crawl-repeat0` and `crawl-repeat1` to a separate Blabbo fixture TSV. Copy questions 8–10 of the original long thread into each. Each starts a new conversation in each mode. These extra repetitions share a fresh index separate from the main run.

The 208 matched turns comprise 126 manual questions, 12 controls, 24 policy questions, 18 Commerce questions, 16 host repeats, three receiving repeats and nine supplier-credit repeats. The follow-up subset and crawl thread overlap the manual results. The privacy thread and its doubling requests overlap the policy suite. Host-managed history includes the additional 16 repeats. The numbers use the previous rubric and exclude extra crawl repetitions and the deliberately limited recovery row. A pass requires the expected behavior, including applicable citation, language, length and tool checks. A pass does not certify every sentence of a response.

Values are previous → current. Median and nearest-rank p95 include application, SQL and provider time. Mode 0 is widget, 1 is Blabbo-managed and 2 is host-managed. The [historical cost assumptions](replay.md#reproduction-and-measurement) are $0.10 uncached input, $0.50 output, $0.01 cache read and $0.125 cache write per million tokens, plus $0.001 per evidence search. The estimates include retries and exclude ingestion, SQL, storage, setup, taxes and other infrastructure. Differences on small samples are sensitive to provider variance.

The SQL-backed suite passed 425 tests and skipped 14 opt-in checks. The 273 passing unit and scoring checks overlap this count. Provider benchmarks ran separately.
