# Margin vocabulary-practice architecture audit

Date: 23 December 2026
Status: Stage 1 and the approved inclusive-range/UI stage are implemented and verified locally. The historical hosted Quick Quiz failure remains unverified.

## Executive result

Margin already has a durable, owner-scoped vocabulary-practice architecture: saved vocabulary is selected into a persisted session, targets and order are snapshotted, AI generation is explicit and bounded, and validated provider output is saved before it is shown. Resume and save-only recovery reuse persisted work rather than regenerating it.

The audit confirmed one written-assessment contract defect, fixed locally in Stage 1. It also found two Quick Quiz recovery gaps; both are now hardened locally, but neither is proven to be the cause of the reported hosted failure. Inclusive section ranges now reuse the existing selection, rotation, ownership, and session snapshot mechanisms.

No paid provider call or hosted request was made. Focused backend tests passed 67/67 and the full frontend suite passed 117/117 with isolated/deterministic fixtures.

## System architecture

```text
Supabase Auth session
        |
        | bearer token; account UUID is the trusted subject
        v
React/Vite VocabularyNotes
  |-- account-scoped resume pointer and written drafts (localStorage)
  |-- explicit Start / Resume / Submit / Retry actions
  v
ASP.NET vocabulary-practice endpoints
  |-- resolve ICurrentUser.UserId
  |-- validate owner + book + session + nested item IDs
  |-- select/snapshot targets, reserve attempts, validate output
  +---------------------+-----------------------+
  |                     |                       |
  v                     v                       v
PostgreSQL via EF       Guarded AI client       Data Protection
sessions/items/         daily shared cap,       account-bound,
attempts/results        strict schema,          expiring save-only
                        sanitized usage logs    recovery payloads
                              |
                              v
                    OpenAI-compatible provider
```

The browser does not access Margin tables through the Supabase Data API. Practice records use the authenticated ASP.NET API and direct EF/Npgsql access. Supabase remains responsible for authentication; private PDF Storage is unrelated to vocabulary-practice persistence.

Primary implementation references:

- UI and local lifecycle: `frontend/src/components/VocabularyNotes.tsx`
- Account-scoped drafts: `frontend/src/writtenPracticeDrafts.ts`
- Supabase session/account scope: `frontend/src/auth.ts`
- Browser API contract: `frontend/src/api.ts`
- HTTP endpoints and owner identity: `backend/Margin.Api/VocabularyPractice/VocabularyPracticeEndpoints.cs`
- Selection, generation, submission, persistence, and recovery: `backend/Margin.Api/VocabularyPractice/VocabularyPracticeService.cs`
- API DTOs: `backend/Margin.Api/VocabularyPractice/Contracts.cs`
- EF entities: `backend/Margin.Api/Domain/Entities.cs`
- EF relationships/indexes: `backend/Margin.Api/Data/MarginDbContext.cs`
- Provider prompts and strict schemas: `backend/Margin.Api/Ai/OpenAiCompatibleAiClient.cs`
- Daily provider-call reservation: `backend/Margin.Api/Ai/GuardedAiClient.cs`
- Written validation: `backend/Margin.Api/VocabularyPractice/WrittenAssessmentValidator.cs`
- Quick Quiz validation: `backend/Margin.Api/VocabularyPractice/QuizQuestionValidator.cs`

## Vocabulary data model

```text
Book (OwnerId)
  |
  +-- VocabularyNote (OwnerId, BookId, ParagraphId, source offsets,
  |                   expression, contextual meaning, source page)
  |
  +-- VocabularyPracticeSession (OwnerId, BookId, scope snapshot,
       |                         mode/status, generation/batch reservation)
       |
       +-- VocabularyPracticeItem (source note/paragraph snapshot,
            |                     stable order, quiz question/answer)
            |
            +-- VocabularyWrittenAttempt (submission ID, revision,
                                          learner writing, assessment,
                                          failure/save state)
```

Important boundaries:

- A note remains the source record. A practice item snapshots the selected expression, meaning, source sentence/page, and order so later note removal or chapter-map edits do not rewrite an existing session.
- `VocabularyPracticeSession.OwnerId` and `BookId` are checked on every service lookup. Nested item/attempt access is reached through that owned session.
- Scope can be whole book, one saved section, or an inclusive saved-section range. The resolved snapshot remains persisted as `ScopeStartParagraphId`, `ScopeEndParagraphId`, and `ScopeTitle`.
- Written attempts preserve revisions. `ActiveWrittenAttemptId` prevents a late result from replacing a newer revision.
- Session-level batch attempt ID, input hash, and lease prevent competing written batches. Quiz generation has a persisted attempt ID and status.
- Provider model/label and sanitized failures are persisted; learner text is not written to provider diagnostic logs.

## Responsibility boundaries

| Layer | Responsible for | Must not do |
|---|---|---|
| Frontend | Choose scope/mode/count, keep account-scoped device drafts and resume pointer, preserve stable request IDs during a mounted attempt, render persisted states, expose explicit retry | Infer ownership, silently retry AI, discard drafts on provider failure |
| API/service | Authorize owner/book/session/item, build candidate pool, rotate and snapshot targets, reserve attempts, match stable IDs, validate output, persist atomically | Trust frontend scope boundaries, attach feedback to unmatched IDs, fill a short section from another scope |
| Provider client | Send bounded structured requests, count actual calls, apply strict schema, log only safe usage/diagnostic metadata | Retry automatically, log prompts, book text, learner answers, keys, or raw response bodies |
| PostgreSQL | Durable sessions, targets, answers, revisions, statuses, and daily shared call count | Expose tables to browser roles or Supabase Data API |
| Data Protection | Carry already validated output through a short-lived, owner/book/attempt-bound save-only retry | Regenerate output or authorize a different account |

## Selection and session lifecycle

### Candidate construction

`VocabularyPracticeService.BuildSessionAsync` first verifies the owned book. A selected section is resolved against that book and translated to an inclusive paragraph reading-order range. Only Ready notes with the same `OwnerId` and `BookId` inside that range are eligible.

Notes are deduplicated by normalized expression plus normalized contextual meaning:

- same expression + same contextual sense: one candidate;
- same expression + different contextual sense: separate candidates.

Practice history is also joined by that key. The most recent quiz, written result, or skip controls current need; lifetime mistakes do not dominate forever. Current mistakes are ranked ahead of minor writing issues/skips, while the remaining rotation favors never-practised and then least-recently-practised candidates. Equal candidates use a SHA-256 tie key derived from the new session request ID. This varies genuinely new sessions while keeping a retried request deterministic.

The selected targets and order are persisted. If a new session would repeat the exact preceding set and another candidate exists in the same scope, one target is replaced. A short scope returns a shorter session and never borrows from elsewhere.

### New session versus Resume

```text
New session                       Resume/retry
-----------                       ------------
new request/session ID            existing persisted session ID
recompute current eligible pool   no reselection
apply ranking and rotation        same targets and order
snapshot selected items           saved questions/answers/feedback
AI only if mode needs generation  zero AI unless user explicitly retries failure
```

The browser resume key is `margin:vocabulary-practice:{accountId}:{bookId}`. Written drafts additionally include account, book, session, and item IDs. Account switching therefore cannot address another account's device draft through the normal application path.

## Written-practice flow

```text
Draft each meaning/sentence --Next word--> device draft only (0 AI)
             |
             v
Submission overview --Submit for review--> reserve batch + persist Pending attempts
             |                                      |
             |                                      v
             |                             1 provider request
             |                                      |
             |                            strict IDs + field validation
             |                                      |
             +---------------------+----------------+
                                   |
                    +--------------+--------------+
                    |                             |
                 valid                         invalid/provider failure
                    |                             |
          atomic database save             persist Failed; keep writing;
                    |                       explicit generation retry only
          saved feedback/revisions
                    |
         DB save fails after validation
                    |
       protected Retry saving payload (0 AI)
```

Batch output must contain exactly the expected stable item IDs. Missing, duplicate, or unexpected IDs reject the whole batch. Validated results are saved atomically. Reopening saved feedback performs no provider call. Save-only recovery is bound to owner, book, session, batch/attempt, input hash, expiry, and current active attempt.

### Confirmed written-assessment defect and local Stage 1 fix

The provider prompt said to return `suggestedCorrection` when useful for meaningful writing. The JSON schema permitted a string independently of `grammarCorrect`. The validator rejected every nonempty correction when `grammarCorrect=true`.

That makes a valid-looking usage correction impossible when grammar is correct but contextual usage is wrong. It also permits the provider contract to produce an object the application contract rejects. The isolated validator fixture reproduces the reported error exactly.

Stage 1 now applies the approved invariant:

- allow a correction only for meaningful writing when usage or grammar needs correction;
- reject a correction when both usage and grammar are correct;
- continue rejecting invented corrections for meaningless writing;
- state the invariant explicitly in both single and batch prompts/schema descriptions;
- retain strict item-ID validation, drafts, prior results, explicit retry, and save-only recovery.

`WrittenAssessmentValidator` now rejects a correction only when both usage and grammar are correct. The provider prompt and strict schema descriptions state that a correction may address usage, grammar, or both; require meaningful writing; and require null when neither needs correction. No response, DTO, persistence, UI, retry, or recovery shape changed.

The exact hosted provider booleans that accompanied the reported correction were not inspected, so the audit does not claim whether that particular correction targeted usage or was wholly unnecessary.

## Quick Quiz flow and state model

```text
Start (stable request ID)
  -> persist session + selected target snapshots + Pending attempt
  -> one vocabulary_quiz_generation provider call
  -> strict question validation
       - exact target-ID set
       - one _____ blank
       - four distinct choices
       - target exactly once
       - exactly one defensible answer
  -> save question snapshots
       -> Ready
       -> or couldntSave + protected Retry saving (0 AI)
       -> or Failed + explicit Try again (new AI call)

Ready -> answer item (0 AI) -> show saved feedback -> next -> Completed
Reload/Resume -> GET saved session (0 AI)
```

Generation, loading, answering, and saving are distinct:

| Phase | Evidence in response | Expected recovery |
|---|---|---|
| Generation | `quizGenerationStatus=failed` plus safe error code/message | Explicit `Try again`; one new provider call |
| Generation is still reserved | `quizGenerationStatus=pending` | Check saved session; never auto-retry |
| Generated output could not be saved | `quizGenerationStatus=couldntSave` plus recovery token | `Retry saving`; zero provider calls |
| Loading/resume | GET session fails or returns a saved state the UI does not render | Preserve pointer on temporary failure; distinguish not-found/auth/network |
| Answering | Ready question is visible but recognition PUT is rejected | Keep unanswered item and stable client submission ID |
| Answer persistence | PUT may have completed but response was lost | Reload session before another answer; server returns the already saved answer |

The valid deterministic adapter completes generation, loading, answering, completion, reopening, duplicate submission, explicit generation retry, and save-only recovery. Consequently, “Quick Quiz is not working” is not reproduced as a general generation/submission defect.

### Confirmed recovery gaps, not a confirmed hosted cause

1. The frontend removes the saved resume pointer after any `getVocabularyPractice` rejection. A temporary network failure is therefore treated like a permanently missing session even though the server record may still exist.
2. A browser disconnect can occur after the API persists the session but before the frontend receives and stores its ID. Request cancellation can leave quiz generation Pending until its lease is stale. The pending UI offers status checking but does not expose an explicit retry once that lease has expired.
3. Recognition requests carry `SubmissionId`, but the server currently gets idempotency from the item's persisted `RecognitionAnsweredAt` state rather than storing that submission ID. Replays are safe after a successful save, but concurrent recognition submissions need explicit regression coverage.

These are evidence-based architectural weaknesses. They could produce a stuck or apparently missing quiz, but no hosted request/response or log currently connects them to the reported occurrence.

## Smallest practical Quick Quiz diagnostic

Open browser DevTools **Network**, clear it, then perform the failing Quick Quiz action once. Select the first failing vocabulary-practice request and record only:

1. method, path, and HTTP status;
2. for a session response: `id`, `mode`, `status`, `eligibleCount`, `quizGenerationStatus`, `quizGenerationErrorCode`, and `quizGenerationError`.

Do not copy the Authorization header, token, questions, answer choices, saved vocabulary, or full response.

That single observation normally identifies the phase:

- `POST .../sessions` with `failed`: generation/validation/provider failure;
- `POST` or `GET` with `couldntSave`: generation succeeded, persistence failed;
- `200` and `ready` but no question: frontend loading/rendering defect;
- recognition `PUT` failure after a visible question: answering/save path;
- browser network error with no response: ambiguous interruption; use the saved session's **Check saved session** action and capture the GET status/fields above.

Only if the response reports generation failure is the matching sanitized Render line needed: `AI call operation=vocabulary_quiz_generation ...`. Its outcome, token counts, finish reason, and safe provider error type/code/parameter are sufficient. Raw provider content is neither necessary nor safe.

## Inclusive section-range implementation

### Learner journey

Notes and Practice setup now share **All saved vocabulary in this book**, **One section**, and **Section range** modes. A range displays explicit **From** and **Through** selectors in the book's saved reading order. Reversed ranges remain visible but are rejected with a plain, accessible validation message rather than silently changing the learner's choice.

Example: selecting Chapter 2 through Chapter 5 and requesting 10 words builds one eligible pool from both inclusive boundaries. If 14 distinct word/sense targets exist, existing ranking and rotation choose 10. If only 6 exist, the session clearly says it will use 6 and never imports four words from Chapter 1 or 6.

### API and selection behavior

- Added nullable `StartSectionId` and `EndSectionId`; retained `SectionId` as the backward-compatible single-section request.
- Resolve both IDs only after verifying the owned book; require both to belong to that book and reject reversed ranges.
- Translate the range to the start section's first reading order through the end section's last reading order, inclusive.
- Build the candidate pool first, then reuse existing deduplication, current-outcome ranking, recency rotation, request-seeded tie ordering, and consecutive-set avoidance unchanged.
- `POST /api/books/{bookId}/vocabulary-practice/eligibility` resolves the identical owned scope and returns the authoritative deduplicated eligible count without an AI call. Session creation uses the same resolver.
- Selection and Notes filtering perform zero AI calls.
- Persist the resolved paragraph-boundary snapshot and a readable scope title. Existing session targets and order remain authoritative for Resume and retry.

### Edge cases

- Duplicate expression/same contextual meaning: deduplicate to one target.
- Same expression/different contextual meaning: keep separate targets.
- Insufficient pool: make a shorter session; never fill from outside the range.
- Zero eligible targets: block Start with plain guidance.
- Unsectioned note: include it in a range only when its stable paragraph reading order lies inside the resolved boundaries; otherwise exclude it. Whole-book scope continues to include it.
- Changed chapter map: a new session uses the current confirmed map. A persisted session retains its original scope snapshot, targets, order, answers, and feedback. It is not silently recalculated or erased.
- Deleted note: an already persisted session remains usable because the item contains a snapshot.

### UI and recovery implementation

- `frontend/src/vocabularyScope.ts` owns saved-order sorting, readable type labels, inclusive boundary checks, note filtering by stable paragraph reading order, request mapping, and expression/sense counting.
- `frontend/src/components/VocabularyScopeControls.tsx` is the shared accessible scope control used by Notes and Practice. Selects are 48 px high; radio rows retain 44 px touch targets; range selectors stack on phones; long titles stay inside the control without widening the viewport.
- Notes filter already-loaded, owner-scoped notes by paragraph reading order. This includes an unsectioned note only when its stable anchor falls within the chosen boundaries.
- The browser keeps a second account/book-scoped pending-session reference while a start request is ambiguous. Because the request ID is also the server session ID, reload can recover a session that was persisted before the response was lost.
- A temporary resume/network failure no longer deletes the saved pointer. Only a confirmed 404 removes it. The learner receives **Check saved practice** instead.
- Quick Quiz actions now distinguish **Retry generation** (a possible provider call) from **Retry saving** (validated output only). A Pending reservation is never retried automatically; an explicit retry is rejected while its bounded lease is active and becomes eligible after expiry.
- Written batch failure uses **Retry assessment**; save-only recovery remains **Retry saving**. Drafts, prior feedback, stable submission IDs, duplicate suppression, and account scoping are unchanged.

### Verification and remaining uncertainty

- Deterministic backend coverage proves inclusive boundaries, short-pool isolation, duplicate sense handling, reversed/missing/foreign scope rejection, owner isolation, and stable resume after section-map removal.
- Existing deterministic coverage continues to prove Quick Quiz malformed-output failure, explicit-only generation retry, duplicate recognition submission, and save-only recovery. New coverage proves a live Pending reservation makes zero extra calls and an expired reservation generates only after explicit retry.
- Frontend unit coverage proves scope ordering/type labels, unsectioned anchor inclusion, duplicate-sense counting, reversed-range validation, account/book-scoped resume references, and distinct retry labels.
- A built isolated React fixture using the actual shared component and production styles was inspected at exact 390, 768, and 1365 CSS-pixel viewports. All reported `scrollWidth` values matched `innerWidth`; phone selects measured 48 px, radio rows 44 px, and keyboard focus was visible. Screenshots are under `frontend/artifacts/browser/vocabulary-scope/`.
- This does **not** establish the cause of the earlier hosted Quick Quiz report. No hosted request/log, authenticated hosted flow, physical iPhone Safari, or real-provider quality check was performed.

No migration is currently expected: the existing session already persists scope paragraph boundaries, title, item snapshots, and order. Implementation should reassess this only if product requirements demand preserving the start/end chapter IDs themselves for auditing or relabelling.

## Ownership and security

- Supabase authentication supplies the account UUID; the API never accepts an owner ID from practice request JSON.
- Service queries require `OwnerId` and `BookId`, and session/item operations are reached through that owned aggregate.
- Section IDs are validated against the already authorized book.
- Candidate notes require the same owner and book.
- Recovery payloads are protected, expire, and include owner/book/session/attempt identity. Wrong-account use is rejected.
- Browser drafts and resume pointers are keyed by account and book; written drafts also include session/item.
- Hardened public tables remain inaccessible to Supabase browser roles. The range proposal adds no browser database path or permissive RLS policy.
- The AI daily call cap is shared across the deployed API/database, not per account. Selection, drafting, navigation, answering a generated quiz, Resume, and save-only recovery do not consume provider calls.

## Failure and recovery inventory

| Failure | Preserved state | Provider retry behavior |
|---|---|---|
| Written provider HTTP/error/timeout | persisted attempts and device drafts; prior Ready revisions | no automatic retry; explicit reassessment only |
| Written invalid output | all submitted writing; no partial feedback | no automatic retry |
| Written database save after valid output | validated output in protected recovery payload | Retry saving, zero AI |
| Quiz provider/validation failure | persisted session and target snapshots | explicit Try again only |
| Quiz database save after valid output | generated questions in protected recovery payload | Retry saving, zero AI |
| Quiz answer replay after completed save | original saved answer | returns saved state, zero AI |
| Resume GET temporary failure | server session survives; local pointer currently does not | zero AI; confirmed recovery gap |
| Client disconnect during generation | persisted session may remain Pending | no automatic retry; recovery UX gap after lease expiry |
| Wrong account/book/session/item | no protected state disclosed | no AI |

## Findings by category

### Confirmed defects

- Written prompt/schema and validator disagreed about corrections when grammar was correct. Fixed and verified locally in Stage 1; not deployed.

### Original recovery gaps and current status

- Fixed locally: a transient Resume GET failure preserves the local session pointer and exposes **Check saved practice**.
- Fixed locally: an interrupted start preserves its stable request/session ID; Pending exposes an explicit retry that the server rejects during the live lease and accepts after expiry.
- Recognition `SubmissionId` is transmitted but not persisted; state-based idempotency works after save, while concurrent submission needs stronger proof.

### Design improvements

- Inclusive start/end section ranges.
- Phase-specific Quick Quiz diagnostic presentation and preservation of resume pointers on temporary failures.
- Explicit stale-Pending retry after the server says the reservation is eligible, never an automatic provider retry.
- Persist or otherwise formally enforce recognition submission identity if concurrency testing demonstrates a race.

### Unverified hosted behavior

- The phase and safe failure code of the reported Quick Quiz occurrence.
- Whether the affected quiz session is Failed, Ready, `couldntSave`, or stale Pending.
- The structured booleans accompanying the hosted written correction failure.
- Real-provider Quick Quiz output quality and budget use for the affected book/session.

## Staged plan and acceptance gates

### Stage 1 - written-assessment contract consistency

Status: implemented and verified locally. The current learner flow and strict output matching remain intact. Prompt, schema descriptions, and validator semantics now agree for usage/grammar corrections.

Acceptance tests:

- grammar correct + usage incorrect + meaningful correction is accepted;
- both usage and grammar correct + correction is rejected;
- meaningless writing + correction remains rejected;
- batch missing/duplicate/unexpected IDs remain rejected;
- failure preserves drafts and prior feedback;
- explicit retry is one new call; save-only retry is zero calls;
- revisions retain stable submission and stale-result protections.

### Stage 2 - Quick Quiz diagnosis and recovery

Status: recovery hardening implemented and verified locally. The minimal hosted diagnostic is still required to identify the historical failure phase; current success is not treated as proof that occurrence was fixed.

Acceptance tests:

- valid generation, malformed output, provider error, timeout, cancellation, and daily-cap failure have distinct saved states;
- Ready reload makes zero calls;
- temporary GET failure retains the account-scoped pointer;
- 404/ownership/sign-out clears or hides inaccessible protected state appropriately;
- stale Pending exposes an explicit retry only after the server permits it;
- save failure reuses generated questions with zero additional calls;
- duplicate/concurrent answer submission preserves one result;
- generation, loading, answering, and saving errors display different safe messages.

### Stage 3 - inclusive section ranges

Status: implemented and verified locally with the backward-compatible request contract, shared Notes/Practice controls, and authoritative eligibility endpoint.

Acceptance tests:

- inclusive start/end boundaries and reversed-range rejection;
- both section IDs must belong to the owned book;
- strict account/book isolation;
- one-word and short pools never fill from another section;
- same word/same sense deduplicates; different senses remain separate;
- unsectioned anchored notes follow the documented boundary rule;
- changed maps affect only new sessions;
- mistake prioritization and rotation remain unchanged within the range;
- a same request ID and Resume retain exact targets/order; a genuinely new session may rotate;
- selection, setup changes, and Resume make zero AI calls.

## Approved product decisions and remaining evidence

1. **Correction meaning approved:** `suggestedCorrection` may revise incorrect contextual usage, grammar, or both.
2. **Range labels approved:** show every saved section in reading order and label its type, including structural sections.
3. **Unsectioned-note rule approved:** include a note only when its stable paragraph anchor lies inside the selected boundaries.
4. **Quick Quiz evidence remains outstanding:** collect the one failing request's sanitized phase fields before selecting a hosted fix.

## Verification record

- `dotnet test backend/Margin.Api.Tests/Margin.Api.Tests.csproj --no-restore --filter "FullyQualifiedName~VocabularyPracticeServiceTests|FullyQualifiedName~WrittenAssessmentValidatorTests|FullyQualifiedName~AiCostControlTests"`: 67/67 passed.
- `npm.cmd test` in `frontend`: 117/117 passed.
- Tests use isolated SQLite/fixtures and deterministic/counting AI. They prove application behavior and call counts, not real-provider quality.
- No browser or hosted journey was performed for this audit.
- Stage 1 focused backend contract/service/provider tests: 65/65 passed. This includes rejecting corrections when `sentenceMeaningful` is false or absent.
- Full backend suite after Stage 1: 308/308 passed.
- Stage 1 Release API build: succeeded with 0 errors and the existing `Microsoft.Bcl.Cryptography` NU1903 advisory.
- No database row, hosted service, migration, credential, provider call, commit, push, or deployment was changed.
- Vocabulary range/recovery verification: focused backend service tests 36/36, full backend suite 323/323, and focused frontend scope/practice/draft tests 20/20; Release solution and frontend production builds passed. The Release build retains the existing `Microsoft.Bcl.Cryptography` NU1903 advisory.
- The initially failing chapter-review assertion also failed against unchanged `HEAD`: the test and service hashes matched `HEAD`, while the assertion still expected a removed generic error sentence. Coverage now checks the current strict `missing_item_id`, `duplicate_item_id`, and `unexpected_item_id` validation reasons. No chapter-review runtime behavior was changed. The complete frontend run passes 120/120.
- Exact isolated Chromium layout checks at 390, 768, and 1365 CSS px had `scrollWidth === innerWidth`. The 390 px journey exercised long section titles, range controls, the eligible count, zero eligible vocabulary, reversed-range validation, temporary network recovery, and Resume with persisted ordered targets. Screenshots were opened and inspected under `frontend/artifacts/browser/vocabulary-scope-review/`. This was a rendered isolated fixture using the production controls and scope functions, not physical iPhone Safari or an authenticated hosted journey.

## Final review conclusion

The scoped implementation passes review. Notes and Practice use the same saved-section ordering and inclusive paragraph-reading-order boundaries; Practice additionally resolves those boundaries and eligibility inside the owner-authorized backend aggregate. The API never accepts an owner ID from the browser. Existing sessions remain snapshots, so Resume does not reselect, reorder, or borrow targets after filter or chapter-map changes.

Ambiguous starts keep one account/book-scoped request ID. Reopening checks that persisted session and does not generate; a duplicate Start with the same ID returns the existing session. Concurrent quiz creation, active generation leases, completed submissions, and protected save-only recovery are covered by counting tests. Provider retries remain explicit, while Retry saving performs zero provider calls.

Remaining limitations are evidence boundaries, not hidden pass claims: the historical hosted Quick Quiz failure phase is still unknown; no authenticated hosted account journey, real provider request, or physical iPhone Safari run was performed; and the isolated browser fixture does not prove Render/Supabase integration. The existing `Microsoft.Bcl.Cryptography` NU1903 advisory remains unrelated release debt.

Release requirements: there is no EF model change, migration, backfill, secret, or new environment variable. Deploy the API from the same commit first, verify health/authenticated eligibility, then rebuild the web service. Both services are required because the API adds the range/eligibility contract and the frontend consumes it. Hosted Supabase remains at the verified 18-migration baseline.
