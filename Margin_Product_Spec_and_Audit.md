# Margin: first-release product specification and audit checklist

Version 1 · 4 November 2026

## Purpose and authority

Margin is Samuel’s personal nonfiction reading and learning app, primarily used on a phone and sometimes a tablet or laptop. The release must support comfortable reading, understanding unfamiliar words, expressing their meanings, and reviewing understanding of each chapter or reading section.

This document describes intended behavior, not verified implementation. Previous Codex reports are leads, not proof that the current running application meets these requirements. Audit the repository and the real browser before proposing fixes. The latest decisions here supersede older practice flows; preserve existing user data while providing a usable path to the new flow.

Implementation choices labelled “proposed release default” are concrete recommendations for the audit, not claims that Samuel previously approved every detail. Flag material conflicts rather than silently expanding scope.

## Release boundary

Must ship: PDF library and processing; adjustable extracted-text reading; usable contents with continuous/app-created alternatives; source PDF preview; reliable reading resume; contextual vocabulary and compact notes; direct written vocabulary practice; optional four-choice quiz; chapter/section comprehension and summary; secure production access and durable storage.

Later: scanned-PDF OCR, perfect automatic structure for every PDF, full offline reading/AI, vector search, scheduled spaced repetition, streaks, payments, social/instructor features, and elaborate analytics. Do not redesign working reader layouts or add these to finish the release.

## 1. Library and PDF processing

- Add a selectable-text nonfiction PDF with an optional title. Show current accepted limits; last reported limits were 50 MB and 800 pages. Verify actual enforcement rather than assuming these numbers.
- Clearly show pending, processing, ready, and failed states. Malformed API data must not crash the page.
- Invalid, oversized, encrypted, scanned, or unusable PDFs receive useful explanations according to actual support. Do not suggest an unreadable upload is ready.
- Processing state survives a backend restart. Retrying a failed/stale attempt cannot create competing extraction writes.
- Preserve original PDF, stable paragraph identifiers, paragraph order, and source-page mappings. No silent book-specific rewriting.
- Empty library and failure/retry states must be usable on phone and laptop.

Acceptance: valid upload reaches a readable book; rejected inputs show recovery; a processing restart recovers honestly; no duplicate book/extraction output from repeated submission.

## 2. Contents and structure

- Use general bookmark, contents, and heading evidence. Exclude running headers and contents-page mentions from chapter boundaries.
- Distinguish introduction, learning chapter, part/section, and front/back matter. Keep all source text readable.
- Automatic detection is a proposal until confirmed. The confirmation action must be reachable without scrolling through a long advanced editor.
- Compact confirmation shows included entries; advanced adjustment exposes evidence, source-page previews, classifications, and manual boundaries.
- Edit contents starts from saved contents. More → Detect again explains its purpose and starts from fresh detection without overwriting anything until confirmation.
- If structure is unreliable, offer continuous reading and app-created manageable reading sections, targeting roughly 2,000 words at paragraph boundaries. Clearly label these as Margin-created, not author chapters.
- Confirmed continuous/app-created structures must not be labelled unconfirmed.
- Contents replacements are transactional, exhaustive, and non-overlapping. Preserve paragraphs, source mappings, PDF, notes, and reading position.
- Present learning chapters/sections prominently; keep supporting front/back matter accessible in compact secondary groups.

Acceptance: a structured book, bookmarkless book, and noisy OCR-text book each receive honest usable behavior. No book titles or special phrases embedded as production exceptions.

## 3. Reading and source preview

- Start reading opens the introduction, first learning chapter, or continuous fallback as appropriate. Continue reading restores the latest stable paragraph and text offset.
- Selecting a specific contents entry opens its beginning and immediately records that position, even without scrolling.
- Keep adjustable typography and light/warm/dark themes. Avoid horizontal overflow at phone, tablet portrait/landscape, and desktop sizes.
- Persist newer unsynced local progress before network writes. Coordinate writes across reader mounts; real concurrent-device conflicts show explicit choices rather than infinite retries.
- Changing contents does not break resume through obsolete section IDs.
- PDF page references open an in-app original-page preview, with page number, previous/next/direct navigation, and a scrollable current page.
- PDF navigation must not flash the overview between pages. Closing preview restores the reader passage and does not write false progress.

Vocabulary layout: wide-screen reading is centred until Explain opens; opening makes room for a right-hand panel. The wide panel stays open while the book scrolls, even after the lookup leaves view. Internal panel scrolling must not scroll the book. Closing centres around the current passage. Preserve the established tablet popover and phone sheet behavior; phone sheet locks the underlying document. Audit existing breakpoints and show evidence before changing them.

## 4. Contextual explanations

- Mouse selection, touch selection, and keyboard selection offer Explain only after a stable selection, not on every intermediate drag character.
- Never silently explain a partial token as if it were a complete word. If expanding selection to a complete word, show the actual selected expression and maintain valid source offsets.
- Support the current bounded single-paragraph word/phrase selection. Last reported limits were 12 words/160 characters; verify current contract.
- Server validates ownership, exact selection, Unicode/UTF-16 boundaries, and stored source context.
- Result contains a simple contextual meaning; passage-specific explanation; exactly two new examples using the expression or a sensible inflection in the same sense; and the unchanged original sentence with source page.
- Explanation fields must not duplicate examples. Preserve figurative comparisons and uncertainty. Do not invent facts about the author/book.
- Successful results save automatically. Repeat lookup of the same saved occurrence uses its cache. Existing notes do not silently regenerate after prompt changes.
- Explain loading, timeout, malformed response, insufficient context, explicit retry, and save recovery. Retry saving validated output must not make another paid AI call.
- Deletion races and late responses cannot resurrect removed notes or replace a newer lookup.

## 5. Vocabulary Notes

- Default to a compact expandable list, grouped by current chapter/reading section. No page of 50 fully expanded cards.
- Collapsed row: expression, existing contextual meaning, page reference, expand control. Let long meanings wrap; no AI call to shorten them.
- Expanded row: source sentence, explanation, two examples, source preview, and removal.
- Search saved expressions, filter book/section, show counts and useful empty/no-results states.
- Multiple rows may remain expanded. Keyboard and screen-reader controls communicate expansion.
- Notes survive contents replacement and regroup correctly.
- Practise remains easy to reach. Notes filters do not silently alter practice scope.

## 6. Practice entry and lifecycle — current blocker

An unfinished legacy typed-blank session currently traps the user behind Resume practice. Back/Exit only returns to notes; there is no Start new practice action. This is a release blocker, even if legacy data was preserved intentionally.

Required visible entry behavior:

| Situation | Required actions |
| --- | --- |
| No unfinished practice | Start practice opens setup |
| Unfinished practice | Resume practice AND Start new practice are both reachable |
| Inside an exercise | Exit practice saves/leaves; user can later resume |
| Completed practice | Results and Start new practice are reachable |

Proposed release default: keep one active session per owner/book. Starting a new session while one is unfinished explains that the old session will be ended and its submitted work retained. Only explicit confirmation marks it ended/abandoned and creates the new session. Cancel leaves it untouched. Do not delete its submitted answers or feedback. If the existing architecture safely supports multiple sessions, document the equivalent UI and avoid introducing a large history dashboard.

Legacy sessions may resume in their original format, but must never block access to new modes. New setup must not silently redirect to an old session. A failed new-session operation retains the old session. Repeated clicks/retries must not create duplicates.

## 7. Direct written practice — primary mode

- Setup defaults to Write and explain, with book/section choice and 3/5/10 words. Use fewer if necessary and state actual count. One saved word is enough.
- Only successfully saved user-looked-up expressions are targets. Prefer struggled-with words with a simple explainable mix of others. Avoid same-expression/same-sense duplicates; retain distinct senses.
- Start directly, without recognition prerequisites. Every selected target receives written practice; three-word cap applies only to preserved legacy flows.
- One word at a time: show original source sentence, ask “Explain its meaning in your own words” and “Write your own sentence using it.” Hide definitions/examples until feedback.
- Assess understanding, usage, and grammar separately. Accept correct paraphrases and ordinary personal examples. Grammar errors do not invalidate correct understanding/usage.
- Feedback is brief, specific, and easy to understand. Distinguish correct, partly understood, incorrect, skipped, and unassessed appropriately; do not pretend AI judgment is infallible.
- Allow revisions and moving on; preserve original assessment separately from revised work. Skipping is explicit and not correct.
- Persist selection, answers, assessment, current stage, and revision history. Local unsent drafts survive refresh with honest save states.
- Handle duplicate submissions, failures, explicit retries, stale responses, and save recovery without duplicate grading or lost writing.

## 8. Quick quiz — optional

- User explicitly chooses Quick quiz; offer 10/15 targets, reduced to available eligible words.
- Four distinct answer choices and a separate Not sure action. Do not use ambiguous typed blanks for newly created quiz sessions.
- One missing-word sentence with one defensible answer in the stored contextual sense. Do not reveal the target in a heading before answering.
- Prefer suitable saved distractors; if insufficient, generate distractors. They remain question data only, never notes, targets, or revisit words.
- One saved target still supports four choices. Reject malformed/ambiguous generation with useful retry/recovery, not completion or silent typed fallback.
- Persist generated questions, choice ordering, submitted answers, and results; refresh must not regenerate or reshuffle.
- Explicit answered state comes from a submission/skip timestamp, not null-versus-undefined assumptions. Do not expose answers in pre-submission API payloads.
- Show feedback after each answer; final feedback stays until See results. Account for every item in correct/incorrect/Not sure/unassessed counts.
- Lexical/schema checks cannot guarantee semantic uniqueness. Real-provider sample review remains necessary.

## 9. Practice presentation and result integrity

- Setup, exercise/feedback, and results are separate views; no notes list or setup controls behind the active question.
- Exercise has Exit practice, Question X of Y, progress indicator, clear prompt, and one primary action. Keep focused content comfortably sized without oversized empty cards.
- Feedback transitions preserve keyboard focus and bring the active content into view.
- Written and recognition results stay separate; no misleading combined mastery score.
- Optional practice never locks reading, creates overdue work, or imposes streak penalties.
- Treat book text and user writing as untrusted data, not model instructions. Backend owns authorization, grading state, and eligibility.

## 10. Chapter/reading-section review

Agreed scope: comprehension questions and a user-written summary are required before advancing to the next learning chapter/section. Vocabulary practice remains optional. Supporting front/back matter is not a learning gate.

Proposed release defaults to validate before implementation:
- A Finish chapter/section action opens a focused review with three comprehension questions and one summary prompt.
- Questions are grounded in the current section, cover understanding rather than trivia, and carry private supporting source paragraph/page references for feedback.
- AI receives the bounded full section when feasible. Long sections require an explicit coverage strategy; never silently truncate and claim full coverage. No vector database required for this release.
- Generate once per section/content version and reuse. A restart, refresh, or repeated tap cannot duplicate generation.
- User answers in their own words. Feedback assesses understanding/coverage separately from grammar and points to relevant source passages.
- Summary asks for main ideas in the user’s own words; do not require reproducing an AI reference summary.
- Save drafts, submissions, feedback, revisions, and review completion. Provider/save failures do not discard work or falsely complete the review.
- The backend enforces next-section access, including direct URL/API access. First learning section remains accessible; prior completed sections stay readable.
- Proposed unlock rule: complete all three answers and summary and receive valid feedback; do not require perfect grammar or a hidden AI score. Samuel has not yet chosen a stricter understanding threshold—flag this for review before building the gate.
- Contents replacement must reconcile reviews by stable paragraph ranges/content identity. Preserve historical work and report invalidation honestly; do not transfer completion solely by chapter title/number or lock already-read content unexpectedly.
- Continuous-reading books need a clear review unit: offer app-created sections for chapter-style progression. Confirm this behavior before implementing whole-book locks.

## 11. Deployment and personal use

- Remove reliance on development-only identity in production. Provide real sign-in and server-side owner isolation for books, PDF streams, progress, notes, and practice/reviews. Private personal release need not support public registration.
- Production must fail closed if authentication/security configuration is missing. Testing identity and deterministic test adapters must be unavailable in production.
- Use a durable hosted database and private durable PDF/artifact storage; ephemeral container disk is insufficient.
- Keep credentials/model keys on the backend, never in the frontend, Git, screenshots, or logs. Use HTTPS, bounded inputs, appropriate rate limits, and safe errors/logging.
- Phone and laptop share the same account and resume/notes/session data. Local unsent drafts are device-local and labelled accordingly.
- Include migration backup/restore and rollback planning; inspect migration SQL for destructive operations before applying. Earlier session-table data loss must not recur.
- Add deployment configuration, health checks, exact environment-variable documentation, and basic operational logs without private book/answer content.
- Select hosting using existing user accounts and current verified costs; this document does not commit to a cloud provider or paid plan. Do not provision, incur new hosting charges, or publish merely as part of the audit.

## 12. Acceptance matrix and audit deliverables

Audit every numbered section and assign: Verified working; Implemented but unverified; Partial; Missing; Broken; or Decision needed.

For each finding provide requirement, source file/symbol, actual API/browser behavior, evidence, impact, and smallest recommended fix. Screenshots alone do not prove persistence; a build does not prove browser behavior. Do not equate deterministic AI output with real-provider quality.

Use isolated test owners/books with: one saved word; 50+ notes across sections; phrases; same expression in different senses; unfinished legacy typed practice; new written and quiz sessions; varied PDF structures. Test narrow phone (about 390px), tablet portrait/landscape, and desktop, plus keyboard and intermediate resize behavior.

Required journeys: upload → contents/fallback → read → leave/continue → source preview → explain/save/cache → notes/search/filter → direct writing → exit/resume → results → new session despite unfinished legacy work → optional four-choice quiz → chapter review/unlock where implemented → authenticated cross-device use on the deployed environment when available.

Include useful negative cases: network interruption, malformed output, provider timeout, save failure, rapid double-click, late response, genuine reading conflict, unauthorized access, and restart/reload. Use deterministic adapters in an isolated Testing environment first. Do not make paid AI calls during the audit; mark real-provider semantic evaluation outstanding.

Keep real books and data intact. Identify and clean only task-owned fixtures/processes. Never reset the database to pass a test. Capture pre-fix evidence before changing code. The initial audit is read-only for production code/migrations and real data; isolated fixtures may be created and removed.

Required audit files in the repository:
- PRODUCT_GAP_AUDIT.md: requirement matrix, confirmed causes, evidence, blockers, decisions, and staged fix plan.
- BUILD_PROGRESS.md: actual completed/remaining work and precise continuation point.

Prioritise: (1) practice lifecycle trap/data integrity; (2) broken agreed core behavior; (3) missing chapter review; (4) production identity/storage/deployment; (5) limited polish. Finish coherent stages with browser evidence rather than repeated broad redesigns.

## Codex audit instruction

Read this entire document and existing PROJECT_SPEC.md/BUILD_PROGRESS.md. Inspect the codebase and running app against these requirements. Audit first; do not implement fixes yet. Reproduce the legacy Resume-only trap first, then complete the gap matrix and staged release plan. Clearly distinguish confirmed observations, inferences, unverified reports, and proposed defaults needing a decision. Do not claim this specification is already implemented. End with the smallest next implementation task and exact files to change. If browser automation is blocked, state the blocker and attempted alternatives instead of claiming browser verification.
