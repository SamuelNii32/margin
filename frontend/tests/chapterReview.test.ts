import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { ChapterReviewSubmissionIds } from '../src/chapterReviewSubmission.ts'
import { chapterReviewDraftKey, loadChapterReviewDrafts, saveChapterReviewDrafts } from '../src/chapterReviewDrafts.ts'
import { resolveChapterReviewInteraction } from '../src/chapterReviewFlow.ts'
import type { ChapterReview } from '../src/types.ts'

const component = readFileSync(new URL('../src/components/ChapterReview.tsx', import.meta.url), 'utf8')
const completed = readFileSync(new URL('../src/components/CompletedChapterReview.tsx', import.meta.url), 'utf8')
const feedback = readFileSync(new URL('../src/components/ChapterReviewFeedback.tsx', import.meta.url), 'utf8')
const reader = readFileSync(new URL('../src/components/Reader.tsx', import.meta.url), 'utf8')
const service = readFileSync(new URL('../../backend/Margin.Api/ChapterReviews/ChapterReviewService.cs', import.meta.url), 'utf8')
const styles = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')

const savedFeedback = {
  status: 'understood' as const, understandingFeedback: 'Saved feedback',
  writing: { spelling: [], grammar: 'Clear.', unclearWording: [], isStructured: true, availability: 'available' as const, grammarFeedbackAvailable: true },
  sourcePages: [1], explanation: null,
}
const reviewState = (feedbackCount: number, summaryFeedback: boolean, status: ChapterReview['status'] = 'inprogress'): ChapterReview => ({
  id: 'review', bookId: 'book', chapterId: 'chapter', sectionTitle: 'Section', status, generationStatus: 'ready',
  generationFailureCode: null, generationFailure: null, generationRecoveryToken: null,
  batchFailureCode: null, batchFailure: null, batchRecoveryToken: null,
  questions: [0, 1, 2].map(index => ({ id: `q${index}`, order: index, prompt: `Question ${index + 1}`,
    draft: index < feedbackCount ? null : `Draft ${index + 1}`, submittedText: index < feedbackCount ? `Saved ${index + 1}` : null,
    revision: index < feedbackCount ? 0 : null, feedback: index < feedbackCount ? savedFeedback : null })),
  summary: { prompt: 'Summary', draft: summaryFeedback ? null : 'Summary draft', submittedText: summaryFeedback ? 'Saved summary' : null,
    revision: summaryFeedback ? 0 : null, feedback: summaryFeedback ? savedFeedback : null },
  canContinueAnyway: false, updatedAt: '2026-12-05T00:00:00Z',
})

test('new unfinished partial legacy and completed reviews choose one explicit interaction flow', () => {
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(0, false)), { mode: 'drafting', draftIndex: 0 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(0, false), 2), { mode: 'drafting', draftIndex: 2 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(1, false), 0), { mode: 'drafting', draftIndex: 1 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(1, false), 4), { mode: 'drafting', draftIndex: 4 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(3, true, 'completed')), { mode: 'results', draftIndex: 0 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(3, true, 'needsrevisit')), { mode: 'results', draftIndex: 0 })
  assert.deepEqual(resolveChapterReviewInteraction(reviewState(3, true, 'inprogress')), { mode: 'drafting', draftIndex: 3 })
})

test('chapter review drafts three questions and summary before one explicit batch submission', () => {
  assert.match(component, /Question \$\{index \+ 1\} of \$\{summaryIndex\}/)
  assert.match(component, /Answer overview/)
  assert.match(component, /Submit for review/)
  assert.match(component, /submitChapterReviewBatch/)
  assert.match(component, /saveReviewQuestionDraft/)
  assert.match(component, /saveReviewSummaryDraft/)
  assert.match(component, /const value = await save\(\); select\(value, index \+ 1\)/)
  assert.doesNotMatch(component, /submitReviewQuestion|submitReviewSummary/)
})

test('reader review invitation remains limited to learning sections', () => {
  assert.match(reader, /requiresChapterReview\(chapter\)/)
  assert.match(reader, /contentsOrigin !== 'continuous'/)
  assert.match(reader, /contentsOrigin === 'appCreated' \? 'Review this section' : 'Review this chapter'/)
})

test('generation and batch results stay strictly grounded and matched', () => {
  assert.match(service, /output\.Questions\.Count != 3/)
  assert.match(service, /Use every supplied paragraph as source coverage/)
  assert.match(service, /ReviewAssessmentValidationException\("missing_item_id"\)/)
  assert.match(service, /ReviewAssessmentValidationException\("duplicate_item_id"\)/)
  assert.match(service, /ReviewAssessmentValidationException\("unexpected_item_id"\)/)
  assert.match(service, /answer\.Contains\(correction\.Original, StringComparison\.Ordinal\)/)
  assert.match(service, /WritingFeedbackAvailability = availability/)
  assert.match(service, /unknown_source_paragraph_id/)
})

test('oversized review responses offer section splitting only for the specific error', () => {
  assert.match(component, /review_section_too_large/)
  assert.match(component, /tooLarge && <button/)
  assert.match(component, /Split into smaller reading sections/)
})

test('generation and batch save recovery are distinct from provider retry', () => {
  assert.match(component, /review_save_failed/)
  assert.match(component, /Retry saving reuses the prepared questions/)
  assert.match(component, /review_batch_save_failed/)
  assert.match(component, /retryChapterReviewBatchSave/)
  assert.match(component, /Retry generation makes a new AI request only when you choose it/)
  assert.match(component, /review_batch_outcome_unknown/)
})

test('completed results paginate questions and summary with direct keyboard-accessible controls', () => {
  assert.match(completed, /review\.questions\.map/)
  assert.match(completed, /summary\?\.submittedText/)
  assert.match(completed, /review-result-tabs/)
  assert.match(completed, /aria-current/)
  assert.match(completed, />Previous</)
  assert.match(completed, />Next</)
  assert.match(completed, /onNavigate\(review\.questions\.length\)/)
  assert.match(completed, /Revise response/)
  assert.match(completed, /Back to contents/)
  assert.match(completed, /Continue reading/)
  assert.match(completed, /Continue anyway/)
  assert.doesNotMatch(completed, /explainReview|submitChapterReviewBatch|startChapterReview/)
})

test('reopened completed and needs-revisit work uses saved results and batched changed revisions', () => {
  assert.match(component, /resolveChapterReviewInteraction\(value, stored\)/)
  assert.match(component, /resolveChapterReviewInteraction\(review\)\.mode === 'results'/)
  assert.match(component, /onBeginRevision=\{beginRevision\}/)
  assert.match(component, /changedRevisionEntries/)
  assert.match(component, /baseRevision: draft\.baseRevision/)
  assert.match(component, /revision-batch:/)
  assert.match(component, /for \(const \[key\] of changedRevisionEntries\) await persistRevisionDraft/)
})

test('empty writing cannot advance or submit as a revision', () => {
  assert.match(component, /Write what you understand, or enter “I don’t know”/)
  assert.match(component, /changedRevisionEntries\.some\(\(\[, draft\]\) => !draft\.text\.trim\(\)\)/)
  assert.match(component, /disabled=\{busy \|\| !text\.trim\(\)\}/)
})

test('feedback explanations sit under understanding and preserve saved feedback on failure', () => {
  assert.match(feedback, /Explain this feedback/)
  assert.match(feedback, /feedback\.explanation/)
  assert.match(component, /explainReviewQuestionFeedback/)
  assert.match(component, /explainReviewSummaryFeedback/)
  assert.match(component, /Your saved feedback is unchanged/)
  assert.ok(feedback.indexOf('feedback.explanation') < feedback.indexOf('review-writing-feedback'))
  assert.match(styles, /\.review-feedback-explanation/)
})

test('review citations render only as readable PDF page links', () => {
  assert.match(feedback, /feedback\.sourcePages\.map/)
  assert.match(feedback, /PDF p\. \{page\}/)
  assert.match(feedback, /Preview original PDF page/)
  assert.doesNotMatch(feedback, /sourceParagraphIds|paragraphId/)
})

test('structured writing feedback separates spelling grammar and uncertain wording while retaining legacy prose', () => {
  assert.match(feedback, /review-inline-correction/)
  assert.match(feedback, /aria-haspopup="dialog"/)
  assert.match(feedback, /Writing corrections/)
  assert.match(feedback, /Unclear wording/)
  assert.match(feedback, /Suggested interpretation:/)
  assert.match(feedback, /feedback\.writing\.isStructured/)
  assert.match(feedback, /Writing feedback/)
  assert.match(styles, /text-decoration: underline wavy/)
  assert.match(styles, /review-inline-correction\.grammar/)
})

test('writing-feedback availability is explicit without inventing a no-error result or making a viewing request', () => {
  assert.match(feedback, /Writing feedback was unavailable for this assessment/)
  assert.match(feedback, /Some writing feedback was unavailable/)
  assert.match(feedback, /grammarFeedbackAvailable/)
  assert.doesNotMatch(feedback, /No grammar (?:errors|issues)/)
  assert.doesNotMatch(feedback, /submitChapterReview|startChapterReview|fetch\(|api\./)
  assert.match(styles, /review-writing-availability/)
})

test('revision drafts survive reload and remain isolated by account book and review', () => {
  const values = new Map<string, string>()
  const storage = { getItem: (key: string) => values.get(key) ?? null, setItem: (key: string, value: string) => { values.set(key, value) }, removeItem: (key: string) => { values.delete(key) } }
  saveChapterReviewDrafts(storage, 'owner-a', 'book-1', 'review-1', { question: { text: 'saved revision', baseRevision: 2 } })
  assert.equal(loadChapterReviewDrafts(storage, 'owner-a', 'book-1', 'review-1').question.text, 'saved revision')
  assert.deepEqual(loadChapterReviewDrafts(storage, 'owner-b', 'book-1', 'review-1'), {})
  assert.notEqual(chapterReviewDraftKey('owner-a', 'book-1', 'review-1'), chapterReviewDraftKey('owner-a', 'book-1', 'review-2'))
})

test('chapter-review submission IDs stay stable for duplicates and change for revisions', () => {
  const ids = new ChapterReviewSubmissionIds(); let next = 0; const create = () => `submission-${++next}`
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'revised response', create), 'submission-2')
  assert.equal(ids.get('summary:1', 'same response', create), 'submission-3')
})

test('understanding outcomes remain textual and independent from writing feedback', () => {
  assert.match(feedback, /Understood/)
  assert.match(feedback, /Partially understood/)
  assert.match(feedback, /Needs revision/)
  assert.match(feedback, /Understanding/)
  assert.match(feedback, /feedback\.writing\.grammar/)
  assert.match(styles, /\.review-assessment\.needs-revision h4/)
})

test('paginated review remains responsive with reachable phone actions', () => {
  assert.match(styles, /\.review-page, \.review-completed-page \{ width: min\(calc\(100% - 32px\), 860px\)/)
  assert.match(styles, /\.review-result-tabs \{[^}]*overflow-x: auto/)
  assert.match(styles, /\.review-result-pagination \{[^}]*grid-template-columns/)
  assert.match(styles, /@media \(max-width: 600px\)[\s\S]*\.review-completed-actions \{[^}]*flex-direction: column-reverse/)
})
