import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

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
  assert.match(component, /Revise answer/)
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

test('completed review remains a single readable phone column with reachable actions', () => {
  assert.match(styles, /\.review-completed-item \{[^}]*display: grid/)
  assert.match(styles, /@media \(max-width: 600px\)[\s\S]*\.review-completed-actions \{[^}]*flex-direction: column-reverse/)
  assert.match(styles, /\.review-completed-actions \.primary, \.review-completed-actions \.secondary-button \{ width: 100%/)
})
