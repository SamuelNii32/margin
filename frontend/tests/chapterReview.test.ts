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

test('chapter review presents three questions, summary, drafts, feedback, and revision actions', () => {
  assert.match(component, /Question \{index \+ 1\} of \{review\.questions\.length\}/)
  assert.match(component, /Summary/)
  assert.match(feedback, /You wrote/)
  assert.match(feedback, /Margin’s feedback/)
  assert.match(component, /Revise response/)
  assert.match(component, /Submit revision/)
  assert.match(component, /Saved response and feedback/)
  assert.match(component, /Continue anyway/)
  assert.match(component, /saveReviewQuestionDraft/)
  assert.match(component, /saveReviewSummaryDraft/)
})

test('reader only invites review for learning chapters and labels app-created sections generically', () => {
  assert.match(reader, /requiresChapterReview\(chapter\)/)
  assert.match(reader, /contentsOrigin !== 'continuous'/)
  assert.match(reader, /contentsOrigin === 'appCreated' \? 'Review this section' : 'Review this chapter'/)
  assert.doesNotMatch(reader, /title\.toLowerCase\(\)\.includes\('section'\)/)
})

test('review generation requires exactly three grounded questions and full source coverage', () => {
  assert.match(service, /output\.Questions\.Count != 3/)
  assert.match(service, /Use every supplied paragraph as source coverage; never silently omit later text/)
  assert.match(service, /question\.SourceParagraphIds\.Any\(id => !allowed\.Contains\(id\)\)/)
})

test('oversized review responses offer section splitting instead of generic retry', () => {
  assert.match(component, /review_section_too_large/)
  assert.match(component, /Split into smaller reading sections/)
})

test('save recovery is distinct from AI generation retry', () => {
  assert.match(component, /review_save_failed/)
  assert.match(component, /Retry saving/)
  assert.match(component, /It will not call the AI provider again/)
  assert.match(component, /Retry generation/)
  assert.match(component, /retryChapterReviewSave/)
})

test('failed generation remains cached until the learner explicitly retries', () => {
  assert.match(component, /Retry generation will make a new AI request only when you choose it/)
  assert.match(component, /retryChapterReview\(book\.id, chapter\.id, review\.id, crypto\.randomUUID\(\)\)/)
  assert.match(service, /if \(existing is not null\)/)
  assert.match(service, /return Map\(existing, paragraphs\)/)
})

test('completed reviews show every persisted question and summary without an AI action', () => {
  assert.match(component, /review\.status === 'completed'/)
  assert.match(completed, /review\.questions\.map/)
  assert.match(completed, /review\.summary\.submittedText/)
  assert.match(completed, /Back to contents/)
  assert.match(completed, /Continue reading/)
  assert.doesNotMatch(completed, /submitReview|retryChapterReview|startChapterReview/)
  assert.match(feedback, /You wrote/)
  assert.match(feedback, /Margin’s feedback/)
  assert.match(feedback, /review-source-separator/)
})

test('submitted feedback stays on the current item until explicit advance', () => {
  assert.match(component, /setReview\(next\)[\s\S]*setEditing\(false\)/)
  assert.doesNotMatch(component, /submitReviewQuestion[\s\S]{0,500}restoreReview\(next\)/)
  assert.match(component, /questionFeedback && !editing/)
  assert.match(component, /onClick=\{next\}/)
  assert.match(component, /sessionStorage\.setItem\(positionKey/)
  assert.match(component, /sessionStorage\.getItem\(positionKey\)/)
  assert.match(component, /rememberIndex\(index\)/)
  assert.match(component, /rememberIndex\(nextIndex\)/)
})

test('empty writing is explained and cannot submit', () => {
  assert.match(component, /Write what you understand, or enter “I don’t know”/)
  assert.match(component, /disabled=\{busy \|\| !currentText\.trim\(\)/)
  assert.match(component, /if \(!currentText\.trim\(\)\)/)
})

test('chapter-review submission IDs stay stable for duplicate attempts and change for revisions', () => {
  const ids = new ChapterReviewSubmissionIds()
  let next = 0
  const create = () => `submission-${++next}`
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'same response', create), 'submission-1')
  assert.equal(ids.get('question:1', 'revised response', create), 'submission-2')
  assert.equal(ids.get('summary:1', 'same response', create), 'submission-3')
})

test('understanding outcomes are visible, textual, and separate from grammar', () => {
  assert.match(feedback, /Understood/)
  assert.match(feedback, /Partially understood/)
  assert.match(feedback, /Needs revision/)
  assert.match(feedback, /Understanding · \{outcome\.label\}/)
  assert.match(feedback, />Grammar</)
  assert.match(styles, /\.review-assessment\.needs-revision h4/)
})

test('completed review remains a single readable phone column with reachable actions', () => {
  assert.match(styles, /\.review-page, \.review-completed-page \{ width: min\(calc\(100% - 32px\), 860px\)/)
  assert.match(styles, /\.review-completed-item \{[^}]*display: grid/)
  assert.match(styles, /@media \(max-width: 600px\)[\s\S]*\.review-completed-actions \{[^}]*flex-direction: column-reverse/)
  assert.match(styles, /\.review-completed-actions \.primary, \.review-completed-actions \.secondary-button \{ width: 100%/)
})
