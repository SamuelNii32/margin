import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { ChapterReviewSubmissionIds } from '../src/chapterReviewSubmission.ts'

const component = readFileSync(new URL('../src/components/ChapterReview.tsx', import.meta.url), 'utf8')
const completed = readFileSync(new URL('../src/components/CompletedChapterReview.tsx', import.meta.url), 'utf8')
const feedback = readFileSync(new URL('../src/components/ChapterReviewFeedback.tsx', import.meta.url), 'utf8')
const reader = readFileSync(new URL('../src/components/Reader.tsx', import.meta.url), 'utf8')
const service = readFileSync(new URL('../../backend/Margin.Api/ChapterReviews/ChapterReviewService.cs', import.meta.url), 'utf8')
const styles = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')

test('chapter review drafts three questions and summary before one explicit batch submission', () => {
  assert.match(component, /Question \$\{index \+ 1\} of \$\{summaryIndex\}/)
  assert.match(component, /Summary/)
  assert.match(component, /Answer overview/)
  assert.match(component, /Submit for review/)
  assert.match(component, /submitChapterReviewBatch/)
  assert.match(component, /saveReviewQuestionDraft/)
  assert.match(component, /saveReviewSummaryDraft/)
  assert.match(component, /const value = await save\(\); select\(value, index \+ 1\)/)
})

test('reader review invitation remains limited to learning sections', () => {
  assert.match(reader, /requiresChapterReview\(chapter\)/)
  assert.match(reader, /contentsOrigin !== 'continuous'/)
  assert.match(reader, /contentsOrigin === 'appCreated' \? 'Review this section' : 'Review this chapter'/)
})

test('generation and batch results stay strictly grounded and matched', () => {
  assert.match(service, /output\.Questions\.Count != 3/)
  assert.match(service, /Use every supplied paragraph as source coverage/)
  assert.match(service, /Review feedback did not match every submitted response/)
  assert.match(service, /Review feedback cited a source outside this section/)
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
  assert.match(component, /Retry review is explicit and may make a new AI request/)
})

test('completed results render all persisted answers, revision controls, and navigation', () => {
  assert.match(completed, /review\.questions\.map/)
  assert.match(completed, /review\.summary\.submittedText/)
  assert.match(completed, /Revise response/)
  assert.match(completed, /Back to contents/)
  assert.match(completed, /Continue reading/)
  assert.doesNotMatch(completed, /submitReview|retryChapterReview|startChapterReview/)
  assert.match(feedback, /You wrote/)
  assert.match(feedback, /Margin’s feedback/)
})

test('reopening completed or needs-revisit legacy work shows results and revisions without generation', () => {
  assert.match(component, /setResults\(value\.status === 'completed' \|\| value\.status === 'needsrevisit'\)/)
  assert.match(component, /\(results \|\| review\.status === 'completed'\) && allFeedback/)
  assert.match(component, /onReviseQuestion=\{openRevision\}/)
  assert.match(component, /setText\(nextIndex < review\.questions\.length \? review\.questions\[nextIndex\]\.submittedText/)
  assert.match(component, /submitReviewQuestion/)
  assert.match(component, /submitReviewSummary/)
})

test('empty writing cannot advance and honest uncertainty is suggested', () => {
  assert.match(component, /Write what you understand, or enter “I don’t know”/)
  assert.match(component, /disabled=\{busy \|\| !text\.trim\(\)/)
  assert.match(component, /if \(!text\.trim\(\)\)/)
})

test('feedback explanations are explicit and preserve saved feedback on failure', () => {
  assert.match(feedback, /Explain this feedback/)
  assert.match(feedback, /feedback\.explanation/)
  assert.match(component, /explainReviewQuestionFeedback/)
  assert.match(component, /explainReviewSummaryFeedback/)
  assert.match(component, /Your saved feedback is unchanged/)
  assert.match(styles, /\.review-feedback-explanation/)
  assert.match(styles, /\.review-overview/)
})

test('chapter-review submission IDs stay stable for duplicates and change for revisions', () => {
  const ids = new ChapterReviewSubmissionIds(); let next = 0; const create = () => `submission-${++next}`
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'revised response', create), 'submission-2')
  assert.equal(ids.get('summary:1', 'same response', create), 'submission-3')
})

test('understanding outcomes are textual and separate from grammar', () => {
  assert.match(feedback, /Understood/)
  assert.match(feedback, /Partially understood/)
  assert.match(feedback, /Needs revision/)
  assert.match(feedback, /Understanding · \{outcome\.label\}/)
  assert.match(feedback, />Grammar/)
  assert.match(styles, /\.review-assessment\.needs-revision h4/)
})

test('completed review remains a readable phone column with reachable actions', () => {
  assert.match(styles, /\.review-page, \.review-completed-page \{ width: min\(calc\(100% - 32px\), 860px\)/)
  assert.match(styles, /\.review-completed-item \{[^}]*display: grid/)
  assert.match(styles, /@media \(max-width: 600px\)[\s\S]*\.review-completed-actions \{[^}]*flex-direction: column-reverse/)
  assert.match(styles, /\.review-completed-actions \.primary, \.review-completed-actions \.secondary-button \{ width: 100%/)
})
