import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { nextUnanswered, practiceCounts } from '../src/vocabularyPracticeState.ts'
import type { VocabularyPracticeItem } from '../src/types.ts'

const notes = readFileSync(new URL('../src/components/VocabularyNotes.tsx', import.meta.url), 'utf8')
const api = readFileSync(new URL('../src/api.ts', import.meta.url), 'utf8')
const css = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')
const drafts = readFileSync(new URL('../src/writtenPracticeDrafts.ts', import.meta.url), 'utf8')
const writtenFeedback = readFileSync(new URL('../src/components/WrittenFeedback.tsx', import.meta.url), 'utf8')
const writtenResults = readFileSync(new URL('../src/components/WrittenPracticeResults.tsx', import.meta.url), 'utf8')

test('vocabulary notes exposes scoped optional practice and a persisted resume pointer', () => {
  assert.match(notes, /Start practice/)
  assert.match(notes, /VocabularyScopeControls/)
  assert.match(notes, /pendingPracticeStorageKey/)
  assert.match(notes, /Choose what to practise/)
  assert.match(notes, /practiceCount === 10/)
  assert.match(notes, /practiceCount === 15/)
  assert.match(notes, /margin:vocabulary-practice:/)
  assert.match(notes, /getVocabularyPractice/)
})

test('empty vocabulary does not present an unusable practice action', () => {
  assert.match(notes, /\(practice \|\| notes\.length > 0\) && <div className="practice-entry-actions">/)
  assert.doesNotMatch(notes, /disabled=\{notes\.length === 0 \|\| practiceLoading\}/)
  assert.match(notes, /notes\.length === 0 && <div className="empty-notes">[\s\S]*No saved vocabulary yet/)
})

test('recognition submission keeps Not sure separate and does not claim mastery', () => {
  assert.match(notes, />Not sure</)
  assert.match(notes, /submitVocabularyRecognition/)
  assert.match(notes, /Recognition is one useful check/)
  assert.match(api, /items\/\$\{itemId\}\/recognition/)
})

test('practice layout has responsive mobile treatment', () => {
  assert.match(css, /\.practice-question/)
  assert.match(css, /@media \(max-width: 600px\)/)
  assert.match(css, /\.practice-page \{ width: calc\(100% - 28px\)/)
})

test('setup, recognition, written, and results are mutually exclusive views', () => {
  assert.match(notes, /type PracticeView = 'notes' \| 'setup' \| 'exercise' \| 'written' \| 'results'/)
  assert.match(notes, /view === 'setup'/)
  assert.match(notes, /view === 'exercise'/)
  assert.match(notes, /view === 'results'/)
  assert.match(notes, /view === 'written'/)
  assert.doesNotMatch(notes, /Written practice and feedback are the next implementation stage/)
})

test('vocabulary notes use independent search, section filtering, and accessible disclosures', () => {
  assert.match(notes, /Search saved words/)
  assert.match(notes, /legend="Show notes from"/)
  assert.match(notes, /matchingNoteCount/)
  assert.match(notes, /filteredGroups\.map/)
  assert.match(notes, /aria-expanded=\{isExpanded\}/)
  assert.match(notes, /aria-controls=\{detailsId\}/)
  assert.match(notes, /expandedNotes/)
  assert.match(notes, /notesInVocabularyScope/)
})

test('compact note rows wrap naturally and become two-column disclosures on phones', () => {
  assert.match(css, /\.note-toggle \{ width: 100%; display: grid;/)
  assert.match(css, /\.note-meaning \{[^}]*overflow-wrap: anywhere;/)
  assert.match(css, /\.note-toggle \{ grid-template-columns: minmax\(0, 1fr\) auto;/)
})

const unanswered = (overrides: Partial<VocabularyPracticeItem> = {}): VocabularyPracticeItem => ({
  id: 'item-1', order: 0, selectedText: null, questionSentence: 'Use _____.', mode: 'typed', choices: [],
  submittedAnswer: null, answered: false, correct: null, skipped: false, answerExplanation: null, sourcePage: 1,
  contextualMeaning: null,
  sourceSentence: null, writtenOrder: null, writtenSkipped: false, writtenAttempts: [],
  ...overrides,
})

test('a serialized null correctness value does not mark a new question answered', () => {
  const item = unanswered()
  assert.equal(nextUnanswered([item]), item)
  assert.deepEqual(practiceCounts([item]), { correct: 0, incorrect: 0, skipped: 0, unassessed: 1 })
})

test('results distinguish correct, incorrect, skipped, and unassessed items', () => {
  const items = [
    unanswered({ id: 'correct', answered: true, correct: true, selectedText: 'bank' }),
    unanswered({ id: 'wrong', answered: true, correct: false, selectedText: 'calm' }),
    unanswered({ id: 'skip', answered: true, skipped: true, correct: false, selectedText: 'break the ice' }),
    unanswered({ id: 'pending' }),
  ]
  assert.deepEqual(practiceCounts(items), { correct: 1, incorrect: 1, skipped: 1, unassessed: 1 })
  assert.equal(nextUnanswered(items)?.id, 'pending')
})

test('practice renders saved feedback before advancing or showing results', () => {
  assert.match(notes, /reviewingItemId/)
  assert.match(notes, /Next question/)
  assert.match(notes, /See results/)
  assert.match(notes, /Reload practice/)
  assert.match(notes, /Correct answer/)
  assert.match(notes, /In this context/)
  assert.match(notes, /`Question \$\{questionNumber\} of \$\{practice\.items\.length\}`/)
})

test('written practice batches saved drafts and keeps revisions and feedback separate', () => {
  assert.match(api, /\/written`/)
  assert.match(api, /items\/\$\{itemId\}\/written/)
  assert.match(api, /written\/batch/)
  assert.match(notes, /Continue to written practice/)
  assert.match(notes, /Explain its meaning in your own words/)
  assert.match(notes, /Write your own sentence using it/)
  assert.match(drafts, /margin:vocabulary-writing:/)
  assert.match(writtenFeedback, /Your response/)
  assert.match(writtenFeedback, /Margin’s review/)
  assert.match(writtenFeedback, /category: 'Meaning'/)
  assert.match(writtenFeedback, /category: 'Usage'/)
  assert.match(writtenFeedback, /category: 'Grammar'/)
  assert.match(writtenFeedback, /Suggested revision/)
  assert.match(writtenFeedback, /written-review-outcome-icon/)
  assert.match(notes, /<WrittenFeedback attempt=/)
  assert.match(writtenResults, /written-results-table/)
  assert.match(writtenResults, /View review/)
  assert.match(writtenResults, /onViewReview\(item\.id\)/)
  assert.doesNotMatch(writtenResults, /<WrittenFeedback|aria-expanded/)
  assert.match(notes, /Back to results/)
  assert.match(notes, /Previous word/)
  assert.match(writtenFeedback, /Revise response/)
  assert.match(notes, /Submit revision/)
  assert.match(notes, /Earlier responses/)
  assert.match(notes, /Skip this word/)
  assert.match(notes, /Retry saving/)
  assert.match(notes, /Next word/)
  assert.match(notes, /Submit for review/)
  assert.match(notes, /Reviewing your responses…/)
  assert.match(notes, /Margin will review your understanding, word usage, and grammar/)
  assert.doesNotMatch(notes, /Get feedback|Check my answers/)
})

test('written-stage transitions expose the header and retain a truthful resume action', () => {
  assert.match(notes, /window\.scrollTo\(\{ top \}\)/)
  assert.match(notes, /restoreResultsScroll/)
  assert.match(notes, /className="practice-topline"/)
  assert.match(notes, /`Written \$\{writtenNumber \+ 1\} of \$\{writtenItems\.length\}`/)
  assert.match(notes, /practice\.status === 'completed' \? 'View results' : 'Resume practice'/)
})

test('unfinished practice exposes resume and a confirmed idempotent replacement path', () => {
  assert.match(notes, /Resume practice/)
  assert.match(notes, /Start new practice/)
  assert.match(notes, /Start a new practice session\?/)
  assert.match(notes, /submitted answers and feedback will remain saved/)
  assert.match(notes, /replaceVocabularyPractice/)
  assert.match(notes, /End previous and start/)
  assert.match(notes, /startRequestId\.current/)
  assert.match(notes, /localStorage\.setItem\(pendingPracticeKey, requestId\)/)
  assert.match(notes, /const sessionId = pendingSessionId \?\? savedSessionId/)
  assert.match(notes, /getVocabularyPractice\(bookId, savedSessionId\)/)
  assert.match(notes, /reason instanceof ApiError && reason\.status === 404/)
  assert.match(notes, /actionInFlight\.current/)
  assert.match(api, /vocabulary-practice\/sessions\/replace/)
  assert.match(api, /previousSessionId/)
})

test('setup defaults to direct written practice and reports the actual eligible count', () => {
  assert.match(notes, /useState<'written' \| 'quickQuiz'>\('written'\)/)
  assert.match(notes, />Write and explain</)
  assert.match(notes, />Quick quiz</)
  assert.match(notes, /practiceCount === 3/)
  assert.match(notes, /practiceCount === 5/)
  assert.match(notes, /eligible.*word\/sense/)
  assert.match(notes, /!eligibilityError && <div className="scope-status"/)
  assert.match(notes, /Margin could not check this scope\. Your selection is still here\./)
  assert.match(notes, /actualPracticeCount/)
  assert.match(api, /vocabulary-practice\/eligibility/)
  assert.match(api, /mode: 'written' \| 'quickQuiz'/)
})

test('quick quiz renders persisted choices and explicit generation recovery without typed fallback', () => {
  assert.match(notes, /currentItem\.mode === 'choice'/)
  assert.match(notes, /practice\.quizGenerationStatus !== 'ready'/)
  assert.match(notes, /retryQuiz\(true\)/)
  assert.match(notes, /retryQuiz\(\)/)
  assert.match(notes, /Retry generation/)
  assert.match(notes, /Retry saving/)
  assert.match(api, /quiz\/retry/)
  assert.match(api, /quiz\/retry-save/)
})
