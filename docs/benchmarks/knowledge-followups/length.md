# Measuring longer knowledge answers

The December 28, 2026 UTC comparison uses [the previous contextual benchmark](context.md) and the same Claude Haiku 5.5 model, 4,096-token ceiling and private-source controls. The application ran in process against isolated SQL databases, private S3 and live Bedrock and Claude. The Commerce fixture used a local synthetic MCP catalog. The [new per-turn measurements](length-results.csv) omit answers, credentials, continuation tokens and source contents.

## How it works

The existing tool-free resolver can return DOUBLE with the underlying search question. The requested length comes from the original answer before memory clipping, excluding Markdown punctuation. The model gets a paragraph budget and fresh evidence. Only a double-length edit on the exact tested Haiku model requests low effort. The normal answer and retrieval limits stay in place.

The service can remove trailing single-line detail bullets marked optional by the model when the rest is already in range and cited. This keeps the original citation indexes and checks every source again, including sources no longer displayed. A model can still misclassify a detail as optional. Check important qualifications against the original sources.

A length miss or token stop allows one more generation after access validation. The retry replaces the previous target and never receives the failed generation. If both answers are cited, the service prefers the closer expansion. An uncited retry cannot displace a complete cited expansion. A failed access check blocks both. If neither answer is longer, Help can ask which part to expand. The numeric target is approximate and a longer supported answer can still miss it.

## Three-mode results

All nine privacy answers stayed on topic and cited the manual. The six attempts to double the previous answer passed the same length threshold, up from four. One required another generation, down from two. Estimated cost for the six expansions fell 15.6% and median turn time fell 25.8%. The full 24-turn policy suite passed, up from 22/24. Its median rose from 5.94 to 7.18 seconds while p95 fell from 23.66 to 14.60 seconds.

| Mode | Prior word counts | Current word counts | Expansion factors |
|---|---|---|---|
| Widget | 185 → 417 → 238 | 129 → 282 → 514 | 2.19×, 1.82× |
| Blabbo-managed | 191 → 354 → 619 | 153 → 352 → 668 | 2.30×, 1.90× |
| Host-managed | 148 → 223 → 524 | 111 → 252 → 485 | 2.27×, 1.92× |

The slowest expansion still took 29.34 seconds, up from 26.99 seconds. Blabbo-managed history spent 1.36 seconds resolving the question, 16.41 seconds on a generation that exhausted the token budget and 9.49 seconds on the successful retry. The rest covers retrieval and application work. Prior traces recorded turn duration only, so there is no direct comparison of retry-generation time alone. Fewer retries reduced typical wait time. This run does not show a faster worst case.

## Matched measurements

| Sample | Passed | Median seconds | p95 seconds | Estimated USD |
|---|---:|---:|---:|---:|
| Manual | 126/126 → 123/126 | 6.00 → 6.18 | 8.27 → 8.81 | 0.30029 → 0.29328 |
| Manual · widget | 42/42 → 42/42 | 6.09 → 6.77 | 8.47 → 8.85 | 0.10061 → 0.10014 |
| Manual · Blabbo-managed | 42/42 → 41/42 | 6.26 → 6.17 | 8.27 → 8.34 | 0.10082 → 0.09670 |
| Manual · host-managed | 42/42 → 40/42 | 5.55 → 5.52 | 7.42 → 8.81 | 0.09886 → 0.09644 |
| Policy suite | 22/24 → 24/24 | 5.94 → 7.18 | 23.66 → 14.60 | 0.06503 → 0.06069 |
| Policy suite · widget | 7/8 → 8/8 | 5.85 → 7.03 | 26.99 → 12.69 | 0.02189 → 0.01960 |
| Policy suite · Blabbo-managed | 8/8 → 8/8 | 6.71 → 7.75 | 16.09 → 29.34 | 0.02061 → 0.02228 |
| Policy suite · host-managed | 7/8 → 8/8 | 5.47 → 7.05 | 23.66 → 12.15 | 0.02253 → 0.01880 |
| Privacy thread | 7/9 → 9/9 | 15.22 → 11.36 | 26.99 → 29.34 | 0.03268 → 0.02818 |
| Doubles | 4/6 → 6/6 | 16.74 → 12.42 | 26.99 → 29.34 | 0.02601 → 0.02194 |
| Doubles · widget | 1/2 → 2/2 | 19.43 → 12.02 | 26.99 → 12.69 | 0.00894 → 0.00647 |
| Doubles · Blabbo-managed | 2/2 → 2/2 | 15.66 → 21.97 | 16.09 → 29.34 | 0.00733 → 0.00937 |
| Doubles · host-managed | 1/2 → 2/2 | 20.52 → 10.38 | 23.66 → 12.15 | 0.00974 → 0.00609 |
| Formatting | 12/12 → 12/12 | 5.70 → 7.14 | 6.97 → 9.25 | 0.02652 → 0.02677 |
| Terms | 3/3 → 3/3 | 3.79 → 4.31 | 4.19 → 4.70 | 0.00583 → 0.00574 |
| Isolation | 12/12 → 12/12 | 1.74 → 1.73 | 5.35 → 6.74 | 0.01146 → 0.01175 |
| Commerce | 18/18 → 17/18 | 4.03 → 3.59 | 6.91 → 5.72 | 0.01936 → 0.01748 |
| Host repeats | 16/16 → 15/16 | 5.76 → 5.23 | 8.03 → 9.82 | 0.03662 → 0.03429 |
| Receiving | 3/3 → 3/3 | 5.67 → 7.70 | 5.68 → 8.57 | 0.00647 → 0.00726 |
| Credits | 9/9 → 9/9 | 5.61 → 6.32 | 6.87 → 7.59 | 0.01946 → 0.01975 |
| Follow-ups | 87/87 → 84/87 | 6.05 → 6.17 | 8.51 → 8.85 | 0.21167 → 0.20379 |

## Token and call totals

| Sample | Uncached input | Output | Cache read | Cache write | Model calls | Searches |
|---|---:|---:|---:|---:|---:|---:|
| Manual | 1,156,041 → 1,145,029 | 114,421 → 106,683 | 134,043 → 130,882 | 1,050 → 1,050 | 224 → 221 | 126 → 124 |
| Manual · widget | 392,019 → 389,398 | 37,671 → 37,282 | 44,331 → 43,281 | 1,050 → 1,050 | 75 → 74 | 42 → 42 |
| Manual · Blabbo-managed | 388,378 → 375,933 | 39,071 → 35,350 | 44,331 → 43,281 | 0 → 0 | 74 → 73 | 42 → 41 |
| Manual · host-managed | 375,644 → 379,698 | 37,679 → 34,051 | 45,381 → 44,320 | 0 → 0 | 75 → 74 | 42 → 41 |
| Policy suite | 200,894 → 194,542 | 41,333 → 33,936 | 27,586 → 26,525 | 0 → 0 | 41 → 40 | 24 → 24 |
| Policy suite · widget | 69,697 → 62,775 | 13,649 → 10,477 | 9,549 → 8,488 | 0 → 0 | 14 → 13 | 8 → 8 |
| Policy suite · Blabbo-managed | 62,442 → 69,720 | 12,556 → 14,433 | 8,488 → 9,549 | 0 → 0 | 13 → 14 | 8 → 8 |
| Policy suite · host-managed | 68,755 → 62,047 | 15,128 → 9,026 | 9,549 → 8,488 | 0 → 0 | 14 → 13 | 8 → 8 |
| Privacy thread | 86,925 → 79,894 | 29,743 → 22,165 | 11,671 → 10,610 | 0 → 0 | 17 → 16 | 9 → 9 |
| Doubles | 66,497 → 59,649 | 26,543 → 19,799 | 8,488 → 7,427 | 0 → 0 | 14 → 13 | 6 → 6 |
| Doubles · widget | 24,731 → 17,582 | 8,868 → 5,383 | 3,183 → 2,122 | 0 → 0 | 5 → 4 | 2 → 2 |
| Doubles · Blabbo-managed | 17,561 → 24,775 | 7,098 → 9,728 | 2,122 → 3,183 | 0 → 0 | 4 → 5 | 2 → 2 |
| Doubles · host-managed | 24,205 → 17,292 | 10,577 → 4,688 | 3,183 → 2,122 | 0 → 0 | 5 → 4 | 2 → 2 |
| Formatting | 93,985 → 94,628 | 9,998 → 10,360 | 12,732 → 12,732 | 0 → 0 | 21 → 21 | 12 → 12 |
| Terms | 19,984 → 20,020 | 1,592 → 1,411 | 3,183 → 3,183 | 0 → 0 | 3 → 3 | 3 → 3 |
| Isolation | 44,934 → 46,773 | 1,802 → 2,010 | 6,333 → 6,333 | 0 → 0 | 12 → 12 | 6 → 6 |
| Commerce | 28,042 → 26,268 | 8,028 → 6,628 | 23,273 → 22,250 | 2,495 → 2,495 | 46 → 44 | 12 → 11 |
| Host repeats | 132,189 → 125,261 | 14,461 → 13,205 | 16,800 → 15,750 | 0 → 0 | 28 → 27 | 16 → 15 |
| Receiving | 20,491 → 20,953 | 2,783 → 4,258 | 3,150 → 3,150 | 0 → 0 | 3 → 3 | 3 → 3 |
| Credits | 72,172 → 73,122 | 6,306 → 6,683 | 9,450 → 9,450 | 0 → 0 | 15 → 15 | 9 → 9 |
| Follow-ups | 829,046 → 809,071 | 81,657 → 73,950 | 93,912 → 90,751 | 0 → 0 | 164 → 161 | 87 → 85 |

## Recovery test and follow-up verification

The [additional measurements](length-recovery.csv) are outside the matched totals. To exercise recovery, append a copy of the privacy TSV row with its first column changed to `retry-expansion`. The test gateway limits only the first expansion attempt on that row’s final turn to 128 output tokens. The resolver and retry use their normal limits. The first attempt reached the cap in each mode. All three retries produced cited expansions in range. Their generation times were 8.91 seconds for widget, 9.91 for Blabbo-managed and 10.22 for host-managed. The artificially shortened first attempts make these turn times unsuitable for comparing normal traffic. The CSV includes provider call durations in order, separately from total request time.

The 208-turn comparison used `e65a1b1`. It scored 123/126 on manual questions, 84/87 on their follow-up subset, 15/16 on additional host repeats and 17/18 on Commerce. All 12 reset and private-source controls, three repeated receiving questions and nine repeated credit checks passed. A missing citation on the host-managed first crawl option remains unresolved. Four other misses resulted from multiline classifications on personal-key expiration, retaining a job after scanning (twice), and a return policy.

On `8109a1c` the resolver retries a malformed multiline response once within the original six-second deadline. It discards the rejected text and still rejects invalid replies. Rerun the first two questions from the long row of each manual and both Commerce orders to reproduce the focused checks. All 12 manual turns passed, including a live malformed response recovered in 624 ms of additional model time. Commerce again scored 17/18. The previously missed return policy passed. All six stock requests selected the right SKU and size, but one Blabbo-managed stock answer appended an incorrect disclaimer about being unable to access the return policy. These replays do not replace any rows from the matched comparison. The complete suite was not rebenchmarked after this last resolver-only change.

During development one uncited Blabbo-managed opening summary left no verified text for either edit. The runtime now gives substantial uncited opening answers (40 or more words) one fresh citation attempt without sending the failed response to the model. An earlier edit retry could also discard a supported expansion for an uncited reply. Automated tests cover both cases. Other intermediate runs included a missed Spanish translation and an overshoot of two words beyond the accepted range. The final policy suite passed all language, format, length and source checks. This small sample does not establish a guarantee.
## Reproduce and interpret

Use the [live setup](README.md#repeat) and [matching manuals and grading rules](long-conversations.md). Run the Blabbo manual with the embedded articles. Prepend the three policy threads from [transformations.tsv](transformations.tsv) to the Blabbo long TSV, then append the recovery row described above. Every row starts a fresh thread. Modes 0, 1 and 2 mean widget, Blabbo-managed and host-managed. Earlier policy attempts used to diagnose retries are excluded, as are separate recovery experiments.

The repeated privacy prompt is relative to the immediately preceding visible answer. Count words without citation markers, retaining internal apostrophes and hyphens. Each double-length request must retain the topic and a valid citation and reach 1.6–2.4 times the prior word count. A shorter request must reduce the word count. Check the language, bullet format, operator access and retention facts, terms and third-party charges separately. This rubric measures the requested task and source identity. It does not check every sentence or guarantee every original detail is preserved.

Tables show previous → current. Subsets overlap. The policy suite includes the privacy thread, formatting and terms. The privacy thread includes the double-length requests. Manual excludes controls. Times include the application, SQL and provider calls and use nearest-rank p95. The small six-turn sample makes p95 equal to the slowest turn. Use the [historical rates](replay.md#reproduction-and-measurement) for all attempts, including retries. These estimates exclude test setup, ingestion, storage, SQL, infrastructure and taxes. Provider latency and answer length vary between runs.

The final SQL-backed test suite on `8109a1c` passed 423 tests with 14 opt-in skips. The 271 unit and scoring checks overlap that total. Live provider fixtures ran separately.
