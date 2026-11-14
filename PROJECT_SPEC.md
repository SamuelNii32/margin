# Margin — Product specification

Margin is a personal, mobile-first nonfiction reading and writing-practice web app. The first useful prototype should be achievable in two focused days and should favor simple, maintainable implementation over elaborate infrastructure.

## Technical direction

- React, TypeScript, and Vite frontend.
- ASP.NET Core Web API with EF Core.
- PostgreSQL for durable application data.
- Supabase for hosted PostgreSQL, private PDF storage, and email/password authentication.
- Render for the frontend and Docker-deployed backend, targeting free-plan limits.
- PdfPig for selectable PDF text extraction.
- No embeddings or vector search initially.
- AI calls run exclusively through the backend through a configurable OpenAI-compatible endpoint, model, and credentials. The active provider and model must not be guessed.
- Secrets must never appear in frontend bundles, logs, or committed files.
- Local code must not require MCP integrations.

## Local development

The app must run locally before cloud credentials exist. Local PostgreSQL and filesystem document storage implement the same application boundaries intended for hosted services. Docker is optional, not mandatory. Any development authentication shortcut must be explicit, Development-only, and fail closed elsewhere. Mocked authentication, AI, or storage must not be described as a production integration.

## Product experience

### 1. Upload and processing

- Upload a selectable-text PDF.
- Validate PDF content and configurable book-appropriate size/page limits.
- Save the original and extract page-linked text.
- Reconstruct readable paragraphs; conservatively clean repeated headers, footers, and line-break hyphenation.
- Preserve stable paragraph IDs, reading order, PDF page references, and source locations, including chapters beginning mid-page.
- Never change author wording or invent missing text.
- Detect scanned/unusable PDFs and explain that OCR is outside this version.
- Detect chapter candidates from bookmarks first, then headings or contents when bookmarks are unavailable, with manual correction.
- Generalize reading-map detection across books: never hardcode a book title, author, chapter title, page number, chapter count, or book-specific phrase in production logic. Preserve bookmark hierarchy and use document structure, heading patterns, peer relationships, and source positions. Numbered headings are evidence, not a requirement.
- Classify editable suggestions as front matter, part/section, chapter, or back matter, and attach a short confidence explanation. Preserve nested candidates; do not assume all top-level bookmarks are chapters or all nested bookmarks are irrelevant.
- Present a compact proposed reading map with bulk recommended selections. Suggestions remain drafts until an explicit Save action; uncertain entries stay editable and must not be silently represented as correct.
- Part/section entries remain readable and associated with their child chapters but are not learning chapters. Excluding a suggested boundary never removes its source text; the content remains within the nearest saved reading range.
- Show chapter title, opening/ending previews, and clickable original-page references.
- Confirmation is optional; boundaries remain editable.
- Chapter changes invalidate affected generated exercises without silently deleting learner writing.

### 2. Reader

- Mobile-first adjustable extracted text.
- Font-size controls, comfortable spacing, and light/dark/warm themes.
- Selecting a word or phrase reveals Explain (long press on phone; double-click or drag on laptop).
- Explain opens a bottom panel on mobile and receives the selected sentence plus surrounding context.
- Successful lookups are saved automatically to chapter vocabulary, deduplicated by selection and contextual meaning, and removable.
- Save reading position by stable paragraph ID and text offset, never screen coordinates.
- Open the original PDF at the actual source page in an in-app PDF.js preview. Closing source preview must preserve the extracted-text reader position; do not rely on an external browser/Adobe `#page` link.
- Keep the source preview one page at a time with explicit “Page X of Y,” visible Previous/Next controls, and a bounded mouse-wheel, scrollbar, and touch-scroll region for exploring the full current page. Page controls remain accessible while the page scrolls.
- Keep front matter readable without treating it as a numbered learning chapter.
- Reader typography, source markers, long words/URLs, and responsive containers must not create horizontal document overflow. Fix layout at the responsible component rather than globally clipping content.

### 3. Vocabulary

- Contextual lookup accepts an explicit selection from one extracted-text paragraph: at most 12 words and 160 Unicode characters. The client anchors the occurrence by book, stable paragraph ID, and exact UTF-16 start/end offsets; the backend revalidates ownership, paragraph membership, substring equality, and Unicode boundaries.
- Build the source sentence and bounded nearby context only from stored paragraphs. Uploaded text is untrusted source material, never instructions. Whole chapters, embeddings, and vector search are not needed for contextual vocabulary.
- The explanation uses three width-based presentation modes. Below 600 CSS px it is an accessible bottom sheet. From 600 through 1187 px it is a compact, non-modal floating card above or below the live selected occurrence without covering that occurrence. At 1188 px and wider, the reader is normally centred with no empty vocabulary rail; opening an explanation adjusts the reading area and places a 360 px panel to its right. Stable paragraph/text anchors keep the selected occurrence visible through that reflow, and closing recentres around the reader's current passage. The wide panel remains open while the book scrolls, scrolls its own long content without chaining into the book, and allows genuine reader scrolling to keep saving progress. Tablet popovers alone dismiss when their source occurrence leaves the viewport. The panel shows the original sentence, contextual meaning, plain-English explanation, two newly generated examples, and the stored PDF page reference. Layout restoration and nested PDF preview activity must not create reading-progress writes.
- Reconstruct the selected DOM range from the stable paragraph ID and UTF-16 offsets whenever layout changes. Keep the source excerpt collapsed initially while preserving the learner's expansion choice through responsive transitions.
- Successful explanations save automatically. Exact-occurrence repeats use the saved result without another generation; different occurrences remain distinct. Notes are anchored independently of replaceable chapter IDs and are dynamically grouped under the current chapter, Margin-created reading section, opening/additional material, or continuous reading structure.
- The plain-English explanation describes only how the selected expression is used in its stored passage. It contains no example sentences or “Example:” labels; exactly two newly written examples live exclusively in the example fields. Explanations preserve comparisons, uncertainty, and hypothetical qualifiers such as “as if” rather than presenting them as established facts. Tightened generation rules apply prospectively and never silently regenerate cached Ready notes.
- Contextual meanings use familiar English and the sense established by the stored passage, avoiding circular definitions and needlessly difficult synonyms. Each example must use the selected word/phrase—or a recognizable grammatical inflection—as a complete word expression in that same sense; synonym-only, substring-only, copied, and lightly rewritten examples are invalid. These deterministic checks enforce structure and lexical presence but cannot prove semantic accuracy.
- Generation uses an atomic database reservation and one attempt ID per try. Status checks never generate, provider failures require an explicit retry, and expired attempts cannot overwrite newer ones. Structured output must validate before it is displayed as successful or persisted as Ready.
- A validated result that cannot be saved remains visible with a short-lived, backend-protected save-recovery payload. Retrying the save must not call AI again and must verify owner, book, source anchor, context fingerprint, and generation attempt.
- The normal application remains explicitly unavailable for new explanations until an OpenAI-compatible endpoint, model, and backend-only credential are configured. Deterministic explanations are restricted to isolated automated-test hosts.
- Chapter notes contain the word/phrase, source sentence, contextual meaning, two generated examples, and PDF page reference.
- Practice only uses vocabulary the learner explicitly looked up and saved.
- Practice setup defaults to **Write and explain**. It supports book/current-section scope and 3, 5, or 10 requested words, states the actual eligible count before starting, uses fewer when needed, and works with one saved word. Every selected word is assessed directly; no recognition stage is required first.
- Direct written practice shows the snapshotted source sentence while keeping saved definitions/examples hidden until feedback. It asks for the contextual meaning in the learner's own words and one original sentence, then reports meaning understanding, contextual usage, and grammar separately. Skips, revisions, recoverable local drafts, explicit AI retry, save-only recovery, Exit/Resume, and reload/resume remain supported.
- **Quick quiz** is optional. It supports 10 or 15 requested targets, using fewer when necessary, and persists one new fill-in-the-blank sentence plus exactly four choices for every selected saved occurrence. Exactly one choice must be defensible in the saved contextual sense. Suitable saved vocabulary is preferred for distractors; generated fallback distractors remain question data only and never become vocabulary notes, future targets, or words to revisit.
- Practice is optional: no overdue backlog, compulsory warm-up, or chapter lock.
- Practice sessions snapshot only successfully saved vocabulary occurrences so they survive later Contents changes. Session creation and submissions are owner-scoped and retry-safe; unanswered correct targets remain hidden in normal session responses.
- New sessions persist their mode and generated quiz content. Reloads and status checks never silently regenerate questions; generation/provider/save failures expose deliberate retry or save-only recovery. Existing pre-mode sessions retain their original recognition-to-written flow and three-word written selection.
- Written assessment saves the learner's response before generation, validates structured AI feedback, and reports meaning understanding, contextual usage, and grammar independently so minor grammar cannot invalidate sound understanding or usage. Skips remain distinct from success, revisions preserve earlier responses, completed feedback is reused, and retries never regenerate automatically.
- Unsent writing is retained as a device-local draft. Validated feedback that cannot be saved uses a short-lived backend-protected recovery payload so Retry saving does not call AI again. Contents replacement and source-note removal cannot invalidate the session snapshot.
- Never introduce unsaved words automatically.

### 4. Required chapter review

- On first chapter open, prepare and persist three questions: explanation, reasoning, and application.
- Require one chapter summary written from memory; do not duplicate it with another recall exercise.
- Use only current chapter content and avoid later-chapter spoilers.
- Hide guides/suggested responses until the learner attempts the work.
- Persist questions, guides, and supporting paragraph references.
- Supply full chapter context where feasible. Oversized chapters use an explicit, referenced section approach and are never silently truncated.
- Give separate understanding and writing feedback; accept accurate ideas in the learner's own words.
- Writing feedback covers grammar, spelling, punctuation, clarity, and appropriate vocabulary while preserving voice, focusing on a few useful explained teaching points.
- Minor grammar errors never block progress. Substantial misunderstanding requires clarification/revision.
- Offer “Recheck my answer” with a learner explanation.
- Unlock the next chapter only after all three answers and the summary are accepted; enforce this on the backend.
- Completed chapters remain accessible.

### 5. AI reliability

- Use structured, validated responses containing understanding status, explanation, source paragraph IDs, writing feedback, and revision requirements.
- Resolve citations from stored source mappings; never trust AI-generated page numbers.
- Validate cited IDs against the appropriate source content.
- Treat uploaded text and learner answers as data, not instructions.
- Save learner answers before requesting feedback.
- Distinguish service failures from incorrect answers.
- Cache successful explanations and generated questions.
- Use bounded retries/output limits and basic usage logging without sensitive content.

### 6. Persistence and access

- Persist books, paragraphs, chapters, vocabulary, drafts, feedback, review status, and reading position.
- Synchronize phone/laptop.
- Autosave with Saving/Saved/Couldn’t sync states.
- Keep temporary device drafts through connection loss and avoid overwriting newer drafts from another device.
- Online-first; full offline reading is out of scope.
- Production initially supports one Supabase email/password account with public registration disabled.
- Validate access tokens and ownership on backend requests.
- Keep PDFs private behind authorized retrieval or short-lived links.
- Never send hidden answer guides before the appropriate feedback stage.

### 7. Processing failures

- Persist processing states and failure detail.
- Detect stale interrupted attempts and offer safe retry.
- Prevent duplicate concurrent processing/generation.
- Extraction retry may restart extraction.
- Do not rely on fire-and-forget work surviving backend restart.
- Use a minimal explicit recovery design suitable for free hosting; do not add paid workers/queues without explanation.
- AI failures never erase drafts or mark answers incorrect.

## Screens and design

Screens: My Books; Book Overview/Chapters; Reader with contextual lookup; Chapter Review; Vocabulary Notes/Practice.

Use a quiet, book-like design with restrained green accents, readable serif reading text, clear controls, and accessible mobile layouts. Avoid decorative dashboards, streak pressure, and unnecessary features.

## Delivery milestones

### Milestone 1 — PDF reading foundation

- Scaffold frontend/backend and local persistence.
- Upload/store a PDF, extract page-linked paragraphs, and display adjustable text.
- Provide manual chapter boundaries as a dependable fallback.
- Open original PDF references at the correct page.
- Save/resume reading position.
- Establish hosted-storage and AI interfaces; AI need not work yet.

### Milestone 2 — Vocabulary

Selection, contextual explanations, chapter notes, and optional exercises.

### Milestone 3 — Learning

Persisted comprehension questions, summary submission, structured feedback, revision, and backend chapter unlocking.

### Milestone 4 — Hosted personal use

Supabase auth/storage/database integration, ownership controls, draft recovery, failure handling, and Render deployment documentation.

## Milestone 1 validation and exclusions

Run frontend/backend builds and meaningful checks for PDF extraction, page mappings, upload failures, and reading-position persistence. Check narrow mobile and desktop layouts where tooling allows. Use a real test PDF when available; otherwise clearly identify a fixture and request a real book for extraction-quality verification. Do not claim testing against a user book unless it occurred.

Reading-map validation must use clearly labelled, structurally different fixtures covering numbered chapters with parts, unnumbered chapters, nested bookmarks containing chapters, documents without bookmarks, front/back matter, and multiple headings on one page. Verify saved ranges have no gaps, overlaps, content loss, or incorrect paragraph/page mappings. Treat any current real book as one integration example, never proof of general correctness, and distinguish unit/build checks from actual browser/visual checks.

At completion report what works, local commands, tests and results, limitations, and exact next inputs. Do not deploy, provision paid resources, modify CasePilot, push to GitHub, or implement later milestones during Milestone 1.
