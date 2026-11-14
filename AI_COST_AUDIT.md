# Margin AI cost audit — 2026-11-09

No paid provider calls were used for this audit. All behavior was verified with deterministic or counting adapters.

## Shared controls

- Every operation passes through one guard: a 25-second default timeout (configurable from 5–90 seconds), a 150,000-character serialized-input ceiling, and a PostgreSQL-backed daily provider-call cap.
- The default cap is 100 attempted provider calls per UTC day. `Ai__DailyCallLimit` changes it. The counter is atomic, survives API restarts, and counts failed/ambiguous calls because the provider may have received them.
- Reaching the cap returns `ai_daily_cap_reached`. Drafts and failed workflow state remain saved; reading and all previously saved results remain available.
- Provider failures and timeouts are never automatically regenerated. The only automatic retries are up to three short database-save retries for an already generated result.
- Output is bounded by `Ai:MaxOutputTokens` (default 450): Explain and a single written revision 450, a written batch `max(800, 450 × response count)` capped at 8,000, Quick quiz 1,800, chapter generation 1,350, and chapter grading 1,350 tokens. Existing hard clamps still apply.
- Successful provider responses log operation, provider label, model, per-operation call number, process call number, input tokens, output tokens, and total tokens. Failed calls log the same identity/count fields with unavailable token counts. Logs never include keys, prompts, book text, selected expressions, drafts, answers, or generated content.

## Feature behavior

### Explain

- **Call trigger:** the first valid lookup for one exact occurrence and source-context hash.
- **Saved/reused:** selected range, source sentence/page/context hash, provider/model, contextual meaning, explanation, and two examples. Reuse is occurrence-specific; words are not cached globally by spelling.
- **Refresh/resume/double-click:** ready, pending, and failed records reload without a call. The unique occurrence reservation makes concurrent duplicate clicks share one generation.
- **Timeout/failure:** saved as failed. Only explicit Try again starts another provider call.
- **Save failure:** the validated output is returned in a signed, expiring recovery token; Retry saving persists it without another provider call.

### Quick quiz

- **Call trigger:** starting a new Quick quiz generates the complete 10/15-item (or smaller eligible) question set in one call.
- **Saved/reused:** session, selected note snapshots, question sentences, four choices, generation attempt, answers, and progress.
- **Refresh/resume/double-click:** loading/resuming is free. Reusing the same request ID returns the saved session; duplicate answer submission is idempotent.
- **Timeout/failure:** the session becomes failed. It stays failed across refresh; only explicit retry calls the provider again.
- **Save failure:** signed recovery preserves all generated questions; Retry saving makes no provider call.

### Written vocabulary feedback

- **Call trigger:** `Next word` only saves a browser draft. `Submit for review` sends all completed, non-skipped responses in one provider request (one to ten items). `Submit revision` grades only that changed response in one additional call.
- **Saved/reused:** each response is persisted under a stable item and submission ID before generation. Meaning, usage, grammar, correction, provider/model, revision, batch lease, and failure state are saved. Skips have no assessment and are never counted as incorrect.
- **Refresh/resume/double-click:** per-item browser drafts and saved attempts recover without a call. Batch IDs, unique submission IDs, and an atomic session lease collapse retries and concurrent clicks. Reopening ready feedback makes zero calls. A deliberate revision gets a new ID and may be graded again.
- **Timeout/failure:** every submitted response remains saved and the batch is marked failed. There is no background retry. Missing, duplicate, or unexpected result item IDs reject the whole output, so feedback cannot be attached to another word.
- **Save failure:** three save-only retries reuse validated output. If all fail, a signed batch recovery token retains all results; Retry saving does not regrade. Active-attempt and batch fingerprints prevent late output from overwriting a newer revision.
- **Limits:** one to ten completed responses, each meaning and sentence at most 2,000 characters, plus the shared serialized-input ceiling. Oversized batches are rejected before a provider call; existing assessments remain available.

### Chapter-question generation

- **Call trigger:** the first review start for a chapter content fingerprint.
- **Saved/reused:** three prompts, private answer guides, grounded paragraph IDs, summary prompt/guide, and generation state.
- **Refresh/resume/double-click:** reopening the same fingerprint returns the existing review. Concurrent starts and repeated request IDs do not generate twice.
- **Timeout/failure:** the review is marked failed; only the visible retry action can generate again.
- **Save failure:** the same generated result receives up to three short database-save attempts; these attempts never call the provider again.

### Chapter-review grading

- **Call trigger:** each new question answer or summary submission.
- **Saved/reused:** drafts are saved separately; submitted text, revision, understanding/grammar feedback, grounded paragraph IDs, and status are persisted.
- **Refresh/resume/double-click:** saved drafts and feedback reload without a call. Submission IDs, input hashes, and database leases collapse duplicates and concurrent submissions. The exact same response is reused; an intentional textual revision can be graded again.
- **Timeout/failure:** the reservation is released, the draft remains, and no background retry occurs.
- **Save failure:** the generated assessment gets up to three database-save attempts without another provider call. A repeated saved submission remains idempotent.

## Expected calls

A representative session with five new explanations, one Quick quiz, one written-feedback batch for three words, and one complete chapter review costs **12 calls**:

- 5 Explain
- 1 Quick quiz generation
- 1 written batch assessment
- 1 chapter-question generation
- 3 chapter-question assessments
- 1 chapter-summary assessment

Refreshes, reopening notes, resuming practice, duplicate clicks, and save-only recovery add **0**. Each intentional written or chapter-review revision adds **1**. An explicit retry after a failed/timeout provider attempt adds **1** and the original failed attempt still counts toward the daily cap.

## Verification

- Backend: 147 tests passed, including the persisted daily cap, aggregate ten-item output budget, sanitized usage logs, one- and ten-word written batches, partial/all-skipped sessions, exact result-ID validation, duplicate/concurrent submission collapse, failure/save recovery, late-result protection, revisions, and the existing AI workflows.
- Frontend: 72 tests passed, including device-draft exit/reload recovery, and the production build completed.

## Before deployment

- Apply migration `20261109143000_AddAiDailyCallBudget` to the deployment database.
- Measure real input/output token distributions per operation from sanitized production logs; tests prove accounting fields, not representative book token volume.
- Set `Ai__DailyCallLimit` from an explicit daily budget using the chosen model's current provider pricing and observed token percentiles.
- Add provider-side budget alerts/limits as a second boundary and verify the hosting network can reach the provider.
- Decide the retention/aggregation destination for usage logs and alert on cap hits, timeouts, rate limits, and save failures.
