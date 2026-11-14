# Margin product gap audit

Audit date: 4 November 2026  
Scope authority: `Margin_Product_Spec_and_Audit.md`, read in full with `PROJECT_SPEC.md` and `BUILD_PROGRESS.md`.  
Change boundary: audit only. No application code, migration, configuration, or real user data was changed.

## Status key

- **working** — verified in current code and by an appropriate current automated, API, relational, or browser check.
- **unverified** — implementation/report exists, but this audit did not establish current behavior.
- **partial** — useful behavior exists, but a required path or level of evidence is missing.
- **missing** — no implementation was found.
- **broken** — current behavior demonstrably violates the requirement.
- **decision needed** — the product specification explicitly leaves a material choice open.

Deterministic test-AI output proves orchestration and persistence, not real-model semantic quality. Synthetic PDFs prove contracts, not extraction quality for every real book.

## Executive conclusion

Margin has a substantial, usable local reading and vocabulary implementation. The practice lifecycle blocker identified by the audit was corrected and verified on 4 November 2026. The remaining release blockers are:

1. **Missing chapter/reading-section review:** the required questions, summary, feedback, review persistence, and backend unlock gate do not exist.
2. **Missing production access and storage:** production startup is deliberately disabled; authentication/token validation, hosted private storage, and deployment configuration are not implemented.

The smallest next release task is now to settle the three chapter-review decisions called out in section 10, then implement one coherent persisted review slice. Do not combine that work with deployment.

## Browser and API evidence collected

All browser work used local Chromium/Playwright Core against the real React frontend, ASP.NET API, PostgreSQL, and filesystem storage, with a unique Testing owner and the Testing-only deterministic AI adapter. No paid AI call occurred. The test cleanup endpoint deleted the fixture books and cascaded data; no real owner ID or real book was targeted.

### Blocker reproduction

- Created an isolated book with three Ready vocabulary notes and an unfinished pre-mode (`legacy`) practice session.
- Opening Vocabulary Notes automatically opened `Question 1 of 3`.
- After **Exit practice**, Notes displayed exactly one action: **Resume practice**.
- **Start new practice** count was 0 and **Practise** count was 0, before and after exiting.
- API evidence: session `mode = legacy`, `status = recognition`, three items.
- No application console error occurred. Two aborted `/api/books` GETs were navigation cancellations, not failed application responses.
- Desktop screenshot: `frontend/artifacts/browser/product-audit/legacy-resume-only-desktop.png`.
- Phone screenshot: `frontend/artifacts/browser/product-audit/legacy-resume-only-phone.png`.
- Machine-readable evidence: `frontend/artifacts/browser/product-audit/legacy-blocker-evidence.json`.

The broader journey also reproduced the same exclusivity with an unfinished **new direct-written** session: Resume = 1, Start new = 0. The fault is therefore lifecycle/UI architecture, not only legacy serialization.

### Post-fix practice lifecycle evidence — 4 November 2026

- An isolated real-browser/API/PostgreSQL run loaded an unfinished legacy session with one submitted answer. Notes displayed **Resume practice** and **Start new practice** together.
- Resume opened the second unanswered legacy question. Exit returned to Notes without ending it.
- Start new opened setup without a write. Cancelling the confirmation left the legacy API status `recognition` and its one answered item intact.
- Confirming created a direct-written session, changed the legacy session to `abandoned`, and retained its submitted Not sure answer. A rapid double-click emitted exactly one replacement request.
- Reloading the application retained the new pointer and Resume reopened the written session.
- A browser-intercepted 503 on a later replacement left the local pointer unchanged and the current server session `written`; Cancel returned to the still-working Resume action. A relational insertion-failure test separately proved the backend transaction rolls back the old status and new row together.
- Desktop and 390×844 layouts were visually inspected; the two phone actions were each 362 CSS px wide within a 390 px viewport with no horizontal overflow.
- Evidence: `frontend/artifacts/browser/practice-lifecycle/evidence.json` and the four PNGs beside it. No paid AI call or real owner data was used.

### Broader isolated journey

- Invalid fake PDF was rejected by the API with HTTP 400 and “The uploaded file is not a valid PDF document.”
- A valid synthetic selectable-text four-page PDF reached Ready and displayed an unconfirmed **Full book** fallback.
- Unreliable detection displayed **Create reading sections**, **Read continuously**, and **Set chapters manually** without saving automatically.
- A four-range manual Contents fixture persisted through a fresh GET.
- Start reading saved a stable paragraph ID at offset 0. PDF preview opened on page 2, navigated to page 3 of 4 while the modal remained mounted, and closing it preserved the reading position. Overview then displayed **Continue reading**.
- A real browser double-click selection generated and saved a deterministic note. Repeating the same occurrence left the deterministic generation call count unchanged.
- A 56-note fixture verified Notes search, expansion, page preview, removal, and a post-removal API count of 55.
- Direct-written setup defaulted correctly and stated the actual count. Written feedback, exit/resume, skips, and results were exercised.
- A Quick quiz exposed four choices, hid the selected target before submission, and retained feedback after **Not sure**.
- The same rendered quiz feedback was resized to 390×844, 768×1024, 1024×768, and 1440×900. No horizontal document overflow, application console error, or failed application request was recorded.
- Evidence: `frontend/artifacts/browser/product-audit/journey-evidence.json` and screenshots in `frontend/artifacts/browser/product-audit/`.

One limitation: the browser upload form’s file-input automation did not submit in this run, so valid/invalid upload was verified through the real API and subsequent browser rendering, not by an end-to-end file chooser action. That is an automation gap, not a confirmed product defect.

## Requirement matrix

### 1. Library and PDF processing

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| partial | Add selectable PDF, optional title, and show/enforce accepted limits | `frontend/src/components/Library.tsx`; `Books/UploadValidator.cs`; `Configuration/PdfProcessingOptions.cs` (50 MiB, 800 pages). Real API accepted the synthetic PDF and rejected an invalid signature. | Limits are implemented and unit-tested. Browser file-chooser submission was not established in this audit; repeat it with a stable upload locator before release. |
| partial | Pending, processing, ready, failed, and malformed statuses are safe | `Library.tsx`; enum serialization tests. Ready was browser-verified; unknown status has a graceful label. | Pending/processing/failed recovery was not exercised in this browser run. |
| partial | Useful errors for invalid, oversized, encrypted, scanned, unusable PDFs | `UploadValidator.cs`; `PdfPigTextExtractor.cs`; extraction tests. Invalid signature returned useful HTTP 400. | Size/page/scanned paths have automated coverage; encrypted/scanned files were not browser-tested now. |
| partial | Processing survives restart and prevents competing extraction | `BookProcessingService.ProcessAsync/RetryAsync` uses a conditional processing claim, persisted states, transaction, and stale threshold. | No durable worker/job exists. An interrupted attempt remains persisted and is manually retryable, but automatic restart recovery was not demonstrated. Browser restart recovery remains unverified. |
| working | Preserve original, stable paragraph IDs/order/pages, no book rules | `PdfPigTextExtractor.cs`, `BookProcessingService.cs`, `LocalDocumentStorage.cs`; extraction/source mapping tests passed. Four-page API fixture retained ordered page mappings. | Keep real-book extraction sampling in release QA. |
| partial | Empty library and failure/retry usable on phone/laptop | `Library.tsx` responsive CSS; empty/ready screens rendered. | Failure/retry was not visually exercised at every width in this audit. |

### 2. Contents and structure

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| partial | General bookmark/contents/heading detection; reject running headers/TOC mentions | `ChapterCandidateDetector.cs`, `RunningMarginDetector.cs`; detector fixtures are in `Margin.Api.Tests`. All 112 backend tests passed. | Current audit used one simple bookmarkless synthetic PDF, not a fresh real structured/noisy-book corpus. General real-book quality remains unverified. |
| working | Classify introduction/chapter/section/front/back matter and retain source text | `ChapterCandidateDetector.cs`; domain `ChapterKind`; `BookOverview.tsx`. Saved fixture rendered opening pages, two chapters, additional material with exhaustive ranges. | — |
| working | Detection stays an explicit proposal with reachable confirmation | `BookOverview.tsx` proposal/confirmation branches. Browser displayed the honest unreliable state and all three alternatives without saving. | — |
| partial | Compact confirmation plus advanced evidence/boundary editor | `BookOverview.tsx` compact and `Adjust chapters` paths; frontend tests pass. | Compact unreliable path was browser-verified; the long advanced editor was not re-exercised in this audit. |
| partial | Edit saved contents; More → Detect again starts fresh and preserves saved data | `BookOverview.tsx` `beginEdit`, re-detection draft initialization; frontend/API tests. | Current browser journey did not exercise cancel/failure from both paths. |
| partial | Continuous and ~2,000-word app-created sections | `ReadingSectionPlanner.cs`; `ChapterContentsService.UseContinuousReadingAsync`; `BookOverview.tsx`. Browser verified the choices were offered. | Planner/persistence have tests, but this audit did not browser-confirm an app-section replacement. |
| working | Confirmed origin is labelled correctly | Book `ReadingStructureOrigin`; API DTOs; `BookOverview.tsx`. Manual fixture returned `origin = manual`; tests cover generated/continuous origins. | — |
| working | Transactional exhaustive replacement preserving source/notes/progress | `ChapterContentsService.ReplaceChaptersAsync/UseContinuousReadingAsync` explicitly begin transactions; relational rollback/coverage tests passed. | — |
| working | Compact presentation of learning vs supporting material | `BookOverview.tsx`; saved fixture screenshot `overview-saved-desktop.png`. | — |

### 3. Reading and source preview

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Start chooses the right entry; Continue restores stable paragraph/offset | `BookOverview.tsx`, `Reader.tsx`, `readingProgress.ts`, `readingPositionCoordinator.ts`. Browser verified Start, server position, leave, and Continue. | — |
| working | Explicit contents entry starts at beginning and records it immediately | `Reader.tsx` navigation intent and initial-position effect; regression tests cover no-scroll departure. | Current audit relied on automated regression rather than repeating that exact browser scenario. |
| partial | Adjustable typography/themes and no overflow at target widths | `Reader.tsx`; `styles.css`. Resize audit found no horizontal overflow at phone/tablet/desktop. | Theme/font controls were not all manually cycled during this audit. |
| partial | Local/server conflict coordination and genuine conflict choices | `readingPositionCoordinator.ts`, `readingPositionSync.ts`, reader conflict UI; regression tests pass. | Genuine two-writer conflict and offline interruption were not browser-reproduced now. |
| working | Contents replacement resumes by stable paragraph, not obsolete chapter | Position DTO stores paragraph ID/offset; replacement service does not mutate paragraphs; relational/frontend tests pass. | — |
| working | In-app one-page PDF preview with page/direct/previous/next and scrolling | `PdfPreviewModal.tsx`/React-PDF integration. Browser opened page 2 and navigated to page 3 of 4; controls and modal remained visible. | Touch scrolling requires physical-device confirmation. |
| working | No page-change overview flash; closing preview preserves progress | Preview shell remains mounted and keys only the page render; browser modal count stayed 1 and server position was unchanged. | Per-frame visual flash cannot be proven by a static screenshot, but DOM/navigation evidence and regression tests support the result. |
| partial | Required wide side panel/tablet popover/phone sheet behavior | `Reader.tsx`, vocabulary position hooks, `styles.css`; extensive earlier browser artifacts and current tests exist. | This audit did not repeat the full successful explanation resize/scroll matrix; physical touch selection remains unverified. |

### 4. Contextual explanations

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| partial | Mouse/touch/keyboard stable selection | `Reader.tsx` selection handlers and settle timers. Browser double-click worked. | Mouse drag, keyboard selection, and native touch handles were not all repeated; physical phone behavior is unverified. |
| partial | Partial-token expansion is visible and offsets remain correct | `selection.ts`/reader selection normalization and frontend tests. | Not browser-exercised in this audit. |
| working | Single paragraph, ≤12 words and ≤160 characters | Reader validation and `VocabularyRequestValidator.cs`; frontend/backend tests passed. | — |
| working | Backend ownership, exact substring, UTF-16/Unicode and stored context validation | `VocabularyService.cs`, source-context builder/validators; ownership and boundary tests passed. | — |
| partial | Meaning, passage explanation, exactly two lexical examples, unchanged source/page | AI contracts/prompts and `VocabularyOutputValidator.cs`; deterministic tests cover duplication/target inflections. | Real-provider semantic accuracy, ambiguity, and familiar-language quality were deliberately not evaluated. |
| working | Auto-save and exact-occurrence cache without regenerating old notes | `VocabularyService` lookup/reservation path. Browser repeat left AI calls at 56 and returned saved data. | — |
| partial | Explicit error/retry/save-only recovery and no paid retry | Vocabulary endpoints/service and protected recovery payload; automated failure/race tests pass. | Unconfigured, timeout, malformed, and save failure were not all browser-replayed now. |
| working | Late/deletion races cannot resurrect data | Attempt IDs, status checks, owner/book existence checks; focused backend tests pass. | — |

### 5. Vocabulary Notes

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Compact grouped expandable list | `VocabularyNotes.tsx`; 56-note fixture rendered collapsed rows grouped by current Contents. | — |
| working | Collapsed and expanded content is correct; no generation | `VocabularyNotes.tsx`; browser expanded a searched note and opened its source page. Deterministic call count did not change. | — |
| working | Search, section filter, counts, empty/no-results | Component state/selectors and 58 frontend tests; search reduced 56 notes to one in browser. | Filter was automated rather than manually exercised in this journey. |
| partial | Multiple disclosures and accessible keyboard/screen-reader state | Native buttons with `aria-expanded`; tests cover disclosure. | No screen-reader or full keyboard audit was run. |
| working | Notes survive/regroup after Contents replacement | Notes anchor to paragraph occurrence rather than chapter ID; service dynamically resolves current range; backend tests pass. | — |
| working | Practise remains accessible without filters changing scope | Filters remain independent. Notes now shows Resume/View results and Start new together when a saved session exists. Browser-verified with legacy and written sessions. | — |

### 6. Practice entry and lifecycle

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | No unfinished practice opens setup | `VocabularyNotes.openPractice`; browser reached setup after completing/clearing the fixture pointer. | — |
| working | Unfinished practice exposes Resume and Start new | `VocabularyNotes.tsx` renders both actions. Browser evidence recorded Resume = 1 and Start new = 1 for an unfinished legacy session. | — |
| working | Exit preserves the session for later resume | `exitPractice` changes only the view; browser exited/resumed direct-written work. | This contributes to the trap only because Start new is absent. |
| working | Completed practice exposes Results and Start new | The shared entry action group renders View results and Start new for completed sessions; frontend regression coverage verifies the branch. | Browser completion-to-new was not repeated in the lifecycle run, but the same Start-new setup path is used. |
| working | Explicit abandon/end with retained submitted work and retry-safe replacement | `VocabularyPracticeStatus.Abandoned`; `VocabularyPracticeService.ReplaceAsync`; `POST .../sessions/replace`. The conditional old-session update and new insert share one transaction. The request ID is the new session ID/idempotency key. Relational rollback, ownership, legacy/current modes, history retention, and retries pass. | — |
| working | One active session replacement behavior | The approved flow explicitly ends the selected unfinished session and makes the returned session the local active pointer. Historical rows/items/feedback remain stored. No destructive migration was needed. | The schema still permits unrelated sessions created through the ordinary start endpoint; the product UI always uses replacement when it has an active pointer. |

### 7. Direct written practice — primary mode

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Written is default; scope; 3/5/10; actual count; one word | Setup in `VocabularyNotes.tsx`; `VocabularyPracticeService.StartAsync`. Browser showed written selected and “3 saved words”; tests cover one word and reduced counts. | — |
| working | Only Ready looked-up targets, struggle-first mix, sense-safe dedupe | Service eligibility/selection and session snapshots; focused tests pass. | Selection strategy is simple and explainable, as required. |
| working | Direct start and every selected target assessed | New-mode branch starts `Written`; no three-word cap for direct mode; browser entered written immediately. | — |
| working | Source shown, two labelled fields, meanings/examples hidden until feedback | Focused written exercise component; browser and frontend tests. | — |
| partial | Separate meaning/usage/grammar quality and nuanced statuses | Structured assessment contract/validator; deterministic feedback browser-verified. | Real-provider judgement of paraphrases, personal examples, and wrong senses is unverified. |
| working | Revisions, move on, skip, original attempt retained | `VocabularyWrittenAttempt` append-only revisions; UI/tests; browser exercised skips/results. | — |
| partial | Persist session/stage/history and local drafts through refresh | Database entities/endpoints and local-draft keying; automated and earlier browser reload coverage. | Network interruption and multi-device draft conflict were not exercised now. |
| partial | Duplicate/failure/retry/stale/save-recovery safety | Submission IDs, attempt reservations, explicit retry and protected save recovery; backend relational tests pass. | Full browser failure-state matrix was not repeated in this audit. |

### 8. Quick quiz — optional

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Explicit Quick quiz with 10/15 reduced to eligible count | Setup mode/count controls; service mode persisted; tests and browser setup path. | — |
| working | Four choices and separate Not sure; no new typed fallback | Quiz item DTO/UI; browser/API recorded exactly four choices and Not sure feedback. | Legacy sessions intentionally retain old typed flow. |
| partial | One defensible same-sense blank without pre-answer target | Generator prompt and structural validator; API returned `selectedText = null` before answer. | Deterministic validation cannot prove semantic uniqueness; real-provider review is outstanding. |
| working | Saved/generated distractors remain question-only | Session snapshots and tests verify note/target counts remain unchanged. | — |
| working | One saved target can produce four choices; malformed output is recovery, not completion | Backend tests cover one-target generated distractors and malformed/ambiguous rejection. | — |
| partial | Persist question/order/answers and avoid regeneration on reload | Database fields, generation attempt state, tests and prior browser reload evidence. | Not reloaded mid-quiz in this audit’s final broad run. |
| working | Explicit timestamps/answered state and hidden targets | Submission fields/DTO projection. API evidence showed unanswered false and hidden target before submission. | — |
| partial | Feedback/final feedback/results account for every item | UI and 58 tests; browser verified feedback. | Full multi-item quiz results accounting was not repeated during this audit. |

### 9. Practice presentation and integrity

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Setup, exercise, results are distinct focused views | `VocabularyNotes.tsx` top-level view branches. Browser setup/exercise/results did not show the Notes list behind them. | — |
| working | Exit, counter, progress, focused prompt and primary action | Practice exercise markup/CSS; current screenshots at four widths. | — |
| partial | Focus and scroll behavior after transitions | Transition effect resets/focuses heading; regression tests pass. | Full keyboard-only journey was not run now. |
| working | Written and quiz results are separate without mastery score | Results rendering and tests. | — |
| working | Optional practice has no locks/backlog/streak | No practice state is referenced by reader/contents authorization. | — |
| working | Backend owns eligibility/state; content is untrusted data | Services re-query owner-scoped snapshots; prompts delimit book/user text as data. | — |

### 10. Chapter/reading-section review

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| missing | Three grounded comprehension questions and one summary | No chapter-review entity, service, endpoint, route, component, or test was found. Only specifications mention it. | This is the largest missing product capability. Implement after the practice blocker. |
| missing | Private guides/source references, bounded long-section strategy, cached generation | No implementation found. | Design source-range snapshots and explicit chunk coverage before AI work. |
| missing | Drafts, submissions, separate understanding/writing feedback, revisions/recheck | No implementation found. | Reuse written-practice reservation/recovery patterns where appropriate, not its vocabulary schema. |
| missing | Backend next-section gate and preserved completed access | No authorization gate exists on reader/chapter endpoints. | Must be backend-enforced and tested by direct API access. |
| decision needed | Unlock threshold | Spec proposes valid feedback on all three answers and summary, with no perfect grammar/hidden score; stricter understanding threshold is unapproved. | Confirm rule before implementing the gate. |
| decision needed | Continuous-reading review unit | Spec proposes requiring app-created sections for chapter-style progression rather than a whole-book lock. | Confirm before implementation. |
| decision needed | Contents replacement reconciliation | Stable range/content identity and historical preservation are proposed, but exact invalidation/unlock behavior needs product approval. | Decide before schema is finalized. |

### 11. Deployment and personal use

| Status | Requirement | Code and current evidence | Finding / smallest follow-up |
|---|---|---|---|
| missing | Real production sign-in and token validation | `Program.cs` registers only `DevelopmentCurrentUser`/`TestingCurrentUser`; no auth middleware or Supabase/JWT validation exists. Owner filters do exist in services. | Implement production auth before any deployment. |
| working | Fail closed without production auth; test adapter unavailable normally | `Program.cs` throws outside Development/Testing and selects deterministic AI only in explicitly enabled Testing. `DevelopmentCurrentUser` also rejects other environments. | A runtime launch attempt was inconclusive because launch settings forced the occupied development URL and Windows DPAPI logging failed; the code path is explicit and unit/build-safe. Add a production-startup integration test. |
| missing | Durable private hosted PDF/artifact storage | Only `LocalDocumentStorage` is registered. `IDocumentStorage` provides a useful boundary, but no Supabase/private hosted implementation exists. | Implement hosted storage and authorized retrieval. |
| partial | Backend-only credentials, HTTPS, limits, rate limits, safe logs/errors | AI secrets are backend configuration/user-secrets; no secret reached browser evidence. Input limits and problem details exist. | No application rate limiting or production HTTPS/forwarded-header setup was found. Operational log privacy needs deployment review. |
| missing | Same authenticated account across phone/laptop | Durable DB exists locally, but there is no production identity/account integration. | Supabase email/password + server token validation is the planned direction. |
| partial | Migration review, backup/restore, rollback | EF migrations and migration SQL inspection are documented; relational tests exist. | No production backup/restore/rollback runbook exists. BUILD_PROGRESS records an earlier local session-table loss, increasing priority. |
| missing | Deployment config, health/ops docs, exact env docs | `/api/health` exists and README has local setup, but no Docker/Render deployment configuration or complete production environment guide was found. | Add after auth/storage choices. README also contains stale milestone claims. |
| decision needed | Hosting/provider/cost selection | Product direction mentions Supabase/Render, while the authoritative audit spec says current accounts/costs must be verified before commitment. | Verify current plans and user accounts before provisioning; audit did not browse or provision. |

### 12. Acceptance and QA coverage

| Status | Requirement | Evidence | Finding / smallest follow-up |
|---|---|---|---|
| working | Current automated suites/builds | Backend: 112/112 passed (two nullable warnings in test code). Frontend: 58/58 passed. Backend Release build passed with 0 warnings/errors. Frontend production build passed, 117 modules. | Keep these as release gates. |
| partial | Required full journey | Upload API → contents fallback → read/continue → preview → explain/cache → Notes → direct writing → exit/resume/results → new session despite unfinished legacy → quiz was exercised across the audit and lifecycle follow-up. | Chapter review and authenticated deployed use are missing. |
| partial | Phone/tablet/desktop | 390×844, 768×1024, 1024×768, and 1440×900 rendered without horizontal overflow; final screenshots were visually inspected. | These are desktop-browser emulations. Native touch handles, browser chrome, safe areas, and physical-device performance remain unverified. |
| partial | Negative/failure cases | Invalid PDF, cache/no second call, removal, not-sure, idempotency/failure/race automated tests. | Network interruption, provider timeout, save recovery UI, genuine reading conflict, restart recovery, and unauthorized deployed requests were not all browser-replayed. |
| working | Fixture isolation and cleanup | Unique Testing owner; cleanup endpoint returned successful deletion. Harness targeted only that owner. | Retain screenshots/evidence; remove disposable scripts/storage. |

## Confirmed causes versus hypotheses

### Confirmed

1. **Practice lifecycle trap (resolved 4 November 2026):** the original cause was the exclusive frontend pointer/action plus missing backend end/replace lifecycle. The current implementation adds paired actions and an atomic idempotent replacement endpoint while retaining historical rows. Post-fix browser and relational evidence is recorded above.
2. **Chapter review is absent:** repository search and endpoint/domain inspection found no implementation, not merely a hidden route.
3. **Production is intentionally disabled:** `Program.cs` throws for non-Development/non-Testing and registers no production identity. Only local filesystem storage is wired.
4. **Processing recovery is explicit/manual:** persisted state and a conditional stale retry exist; no fire-and-forget task or durable worker exists. Automatic recovery after a crash is not implemented.
5. **README is stale in places:** it still describes some already-implemented vocabulary/practice behavior as absent. This is documentation drift, not an application defect.

### Not confirmed / still hypotheses

- The failed file-input automation does not establish a broken upload form; the API and browser-rendered uploaded book worked.
- Deterministic output does not establish that the configured real model consistently judges vocabulary writing or creates semantically unique quiz choices.
- Synthetic extraction fixtures do not establish that every structured, noisy OCR-text, encrypted, or very large real PDF behaves correctly.
- Browser viewport emulation does not establish physical-phone touch selection/menu behavior.
- The failed production launch attempt did not exercise the intended guard because launch settings selected the occupied development URL; production fail-closed is supported by direct code evidence but should gain a dedicated automated startup test.

## Prioritised first-release plan

### P0 — Remove the practice lifecycle trap — completed 4 November 2026

Implemented the owner-scoped, idempotent transactional replacement, preserved history, exposed the paired actions, and verified legacy/direct-written, cancellation, confirmation, double-click, failure, refresh, and phone/desktop. Quick-quiz replacement is covered by backend tests; completed-session Start new is covered by the shared UI branch/front-end regression but was not repeated in the final browser fixture.

### P1 — Implement required chapter/section review

First confirm the unlock threshold, continuous-reading review unit, and replacement reconciliation rules. Then implement snapshots, three question types, summary, private guides/references, draft/submission/revision persistence, structured feedback/recovery, and backend gating. Reuse proven reservation/idempotency/save-recovery patterns. Do not silently truncate long sections.

### P2 — Production identity, private storage, and owner isolation

Implement Supabase-compatible token validation (or the approved equivalent), one-account sign-in with registration disabled, production-safe authorization on every book/PDF/progress/note/practice/review path, and a durable private `IDocumentStorage` implementation. Add unauthorized/direct-object tests. Keep Testing disabled outside the explicit Testing environment.

### P3 — Deployment and operational safety

Choose hosting after verifying current plan limits. Add Docker/Render or approved deployment artifacts, migrations with reviewed SQL, backup/restore/rollback runbook, durable data-protection keys, rate limits, forwarded HTTPS configuration, safe operational logs, health checks, and exact environment documentation. Correct stale README claims.

### P4 — Release verification and limited hardening

Run the complete matrix with representative real PDFs, restart/recovery, provider failures, authenticated two-device sync, and physical phone/tablet selection. Use a tightly bounded real-provider sample only after configuration approval. Fix only demonstrated defects; keep OCR/offline/vector search/spaced repetition out of scope.

## Smallest recommended next implementation task

Resolve only the three section-10 product decisions—unlock threshold, continuous-reading review unit, and Contents-replacement reconciliation—and record the approved rules. Then the smallest implementation slice is persisted generation of the three grounded questions plus one summary prompt for a single learning section, with idempotent generation and private source references. Do not add unlocking or deployment in that first slice until persistence/reload behavior is proven.
# Written-practice feedback follow-up — 2026-11-06

The previous audit marked written assessment quality as partial. This follow-up separates learner writing from Margin’s feedback in the focused practice view and adds generic structured assessment states for partial meaning and meaningless sentences. The existing nullable `MeaningUnderstood` persistence is retained: `true` is understood, `null` is partial, and `false` needs another look. Provider instructions now require essential contextual meaning rather than an associated concept, and forbid invented corrections for nonsense. Deterministic validator/service tests cover these cases.

Historical saved feedback is intentionally unchanged. Real-provider semantic quality for paraphrases, wrong senses, personal examples, and figurative/qualified passages still needs bounded evaluation after provider configuration; deterministic fixtures cannot prove semantic accuracy.

## Chapter/section review implementation update - 2026-11-08

The earlier chapter-review rows described this capability as missing. That finding is now superseded by `backend/Margin.Api/ChapterReviews`, the reader invitation in `frontend/src/components/Reader.tsx`, and `frontend/src/components/ChapterReview.tsx`.

Current status is **partial / locally implemented**:

- Working in code and automated checks: exactly three generated questions plus a summary prompt; full paragraph-range input with validated source IDs; private guides; persisted drafts, submissions, revisions and feedback; source-page preview buttons; deterministic generation caching; explicit generation retry; `Continue anyway`; and a backend reader gate for the next learning chapter/section.
- Working rule: the first learning chapter/section is open; a previous review with `Completed` or `NeedsRevisit` unlocks the next; completed sections remain readable; continuous, front, and back matter are not gated.
- Migration reviewed and applied locally: `20261107232147_AddChapterReviews` is additive and does not drop or reset existing data.
- Automated evidence: backend 123/123 and frontend 62/62 passed; frontend production build passed.
- Not verified in this session: real browser phone/desktop review journey, direct API gate through a running host, real-provider question quality, and physical-device interaction. Browser automation was unavailable, so these are not claimed from screenshots.
- Remaining hardening: provider-token-aware chunking for unusually large sections needs an explicit bounded strategy; production auth/storage/deployment remain separate release work.

The smallest next task is a focused browser/integration harness for the review journey and direct gate, using an isolated deterministic fixture, followed by only demonstrated fixes.

## Chapter-review API unlocking verification - 2026-11-08

Live direct-HTTP verification used local PostgreSQL, a random test owner, a four-section synthetic PDF, and deterministic AI. The fixture was removed afterward; real books and notes were untouched. First section reader: **200**. Second section before review: **423**, with no paragraph text in the response. After an understood first review, first and second readers were **200/200**.

The run reproduced and fixed a gating defect: `NeedsRevisit` was treated as sufficient unlock evidence before the learner selected Continue anyway. The additive `ProgressionGranted` flag now keeps the next section at **423** until that explicit action; after Continue anyway it is **200**, the review status remains `needsrevisit`, and the previous section remains readable. Continuous-reading conversion returned `continuous` and its reader returned **200** without a gate.

Migration `20261108035703_GateNeedsRevisitProgression` was applied locally and backfills historical `NeedsRevisit` rows as granted. Backend build passed, backend tests passed **125/125**, and the live API journey passed. Browser/Playwright verification remains outstanding because Playwright was unavailable; no paid AI calls were made.

## Private single-user deployment preparation - 2026-11-08

Status is **partial / locally implemented**. The production access boundary now validates Supabase JWT issuer/audience/signature/lifetime and enforces one configured verified subject. All existing endpoint data access continues to use `ICurrentUser`, so books, PDFs, progress, vocabulary, practice, reviews, and AI actions remain owner-scoped. Production fails closed when auth or Supabase storage configuration is missing. Development and Testing shortcuts are not available in Production.

`SupabaseDocumentStorage` implements the existing storage interface with private service-role API calls and API-mediated PDF range responses; local filesystem storage remains the default for Development. The frontend now has sign-in/sign-out using Supabase email/password sessions, with only the public anon key exposed at build time.

Evidence: backend build passed with no warnings; backend tests **125/125**; frontend tests **63/63**; frontend build passed. Missing-production-config startup was verified to fail closed. A local bearer smoke harness generated tokens that the JWT middleware rejected, so authenticated success/wrong-account 403 and hosted upload/range preview remain **unverified**, as does a real Supabase project. No cloud resources, credentials, or real data were changed.

The exact first-deployment setup and local-data migration precautions are documented in `README.md` and the corresponding BUILD_PROGRESS section. The next smallest task is to fix the local JWT smoke fixture or add a focused authenticated integration test, then verify the same flow against a disposable Supabase project before deployment.

## Chapter-review hardening update - 2026-11-08

The concurrent-assessment gap is now addressed in `ChapterReviewService`: each question and summary has an atomic, leased reservation and input fingerprint. Overlapping requests with different IDs cannot both invoke grading or overwrite the stored result; a later changed response is treated as a deliberate revision and can be assessed.

Sections over 120,000 extracted characters now fail honestly with a specific `review_section_too_large` response and a UI action to create smaller Margin reading sections. The source is never silently truncated and the reader is not left with an indistinguishable retry error.

Focused relational tests pass for overlapping submissions, revision assessment, and oversized-section rejection. Full backend tests pass **125/125**; frontend tests pass **63/63** and the production build passes. Generated migration `20261108034012_HardenChapterReviewAssessmentReservations` was reviewed and applied to local PostgreSQL; no real book rows or reading data were changed. A rebuilt API health check on an isolated local port returned `status: ok`; no book/review/AI request was made. Browser journey verification remains unverified because Playwright and a browser connector were unavailable in this session.
