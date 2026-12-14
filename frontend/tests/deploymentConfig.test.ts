import assert from 'node:assert/strict'
import { existsSync, readFileSync } from 'node:fs'
import test from 'node:test'

const renderBlueprint = readFileSync(new URL('../../render.yaml', import.meta.url), 'utf8')
const index = readFileSync(new URL('../index.html', import.meta.url), 'utf8')

test('Render builds the frontend with the public API origin, not the private service host', () => {
  assert.match(renderBlueprint, /key: VITE_API_BASE_URL\s+value: https:\/\/margin-api-mmvc\.onrender\.com/)
  assert.doesNotMatch(renderBlueprint, /RENDER_API_HOST/)
  assert.doesNotMatch(renderBlueprint, /VITE_API_BASE_URL=.*RENDER_API_HOST/)
})

test('Render gives chapter generation and batch grading scoped aggregate budgets', () => {
  assert.match(renderBlueprint, /key: Ai__ChapterReviewGenerationMaxOutputTokens\s+value: '4000'/)
  assert.match(renderBlueprint, /key: Ai__ChapterReviewAssessmentBatchMaxOutputTokens\s+value: '6000'/)
  assert.match(renderBlueprint, /key: Ai__ChapterReviewAssessmentBatchReasoningEffort\s+value: 'none'/)
  assert.match(renderBlueprint, /key: Ai__ChapterReviewFeedbackExplanationMaxOutputTokens\s+value: '900'/)
  assert.doesNotMatch(renderBlueprint, /key: Ai__MaxOutputTokens\s+value: '4000'/)
})

test('Render gives generation, batch grading, and feedback explanation bounded operation-specific timeouts', () => {
  assert.match(renderBlueprint, /key: Ai__ChapterReviewGenerationTimeoutSeconds\s+value: '120'/)
  assert.match(renderBlueprint, /key: Ai__ChapterReviewAssessmentBatchTimeoutSeconds\s+value: '120'/)
  assert.match(renderBlueprint, /key: Ai__ChapterReviewFeedbackExplanationTimeoutSeconds\s+value: '60'/)
  assert.doesNotMatch(renderBlueprint, /key: Ai__TimeoutSeconds\s+value: '120'/)
})

test('the Margin favicon is linked and available to the static build', () => {
  assert.match(index, /<link rel="icon" type="image\/svg\+xml" href="\/favicon\.svg" \/>/)
  assert.equal(existsSync(new URL('../public/favicon.svg', import.meta.url)), true)
})
