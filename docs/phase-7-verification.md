# Blabbo Help Phase 7 verification

Use this checklist when the roadmap numbering changes. A merged feature and a verified production workflow are separate milestones.

| Original scope | Delivery | Regression check |
| --- | --- | --- |
| 7A and 7B | #55 and #56 | Compare multiple draft settings, add a page, assign a library and grant visitor access. Each knowledge action requires its own decision. |
| 7C.1 | #57 | Create a multi-setting agent in one review. Check it stays private. |
| 7C.2 | #58 | Assign and remove skills, HTTP tools and MCP bindings on the draft. Check published settings remain unchanged. |
| 7C.3 | #59 and #60 | Review shared definitions and affected agents. Test connections and discover tools separately. Keep secrets in the secure editors. Discovery must never run or assign a tool. |
| Original 7C.4 | 7D, #61 | Create an integration, issue a key once, dismiss it and revoke it. Inspect chat history for leaks. |
| Original 7C.5 | 7E, #62 and deletion follow-up | Publish, enable, disable and delete each require a separate review. |
| Original 7C.6 | Cross-feature verification | Run the checks below before closing Phase 7. |

## Automated checks

Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~PrivateHelpRequiresBothIdentitiesAndReadsOnlyTheSelectedOwnersSettings`, then the full suite. Check all seven cases actually ran. They use TestServer, SQLite and simulated model and external requests. Run `python3 scripts/test-help-navigation.py` and `bash scripts/test-widget-markdown.sh` for browser behavior with fixtures.

In the lifecycle case, confirm that declined, expired, replaced, cross-session, wrong-target and replayed decisions cannot apply a change. A changed hosted integration invalidates the old comparison. Request a new review and check the new decision succeeds exactly once. Deletion requires the exact name, preserves the integration and rejects an enabled target. The site Help agent stays protected.

## Production acceptance

1. Match the public health revision and manual digest to the deployed commit. Wait for the index worker to finish and verify the previous manual stayed available.
2. In a pilot workspace choose a disabled, unpublished test agent with no allowed origins or visitor grants. Record initial status and audit counts. After each proposal confirm no mutation occurred. Get the owner's separate approval for each action.
3. Publish and verify disabled status and an unavailable embed. Enable and verify the embed loads. Disable and verify it is unavailable again. Expect exactly one corresponding audit event per approved action.
4. For deletion use a separately authorized disposable agent. Decline once and verify it remains. Review retained data, confirm the name and approve only with explicit permission. Verify dashboard removal, session revocation and preservation of shared resources.
5. Check a second account cannot resume the first account's review. If a response is lost, inspect state and audit events before requesting another review. Record any unrun live checks separately from fixture results.
