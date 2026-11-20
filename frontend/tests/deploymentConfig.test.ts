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

test('Render gives only chapter-review generation its larger output budget', () => {
  assert.match(renderBlueprint, /key: Ai__ChapterReviewGenerationMaxOutputTokens\s+value: '4000'/)
  assert.doesNotMatch(renderBlueprint, /key: Ai__MaxOutputTokens\s+value: '4000'/)
})

test('Render gives only chapter-review generation its longer provider timeout', () => {
  assert.match(renderBlueprint, /key: Ai__ChapterReviewGenerationTimeoutSeconds\s+value: '120'/)
  assert.doesNotMatch(renderBlueprint, /key: Ai__TimeoutSeconds\s+value: '120'/)
})

test('the Margin favicon is linked and available to the static build', () => {
  assert.match(index, /<link rel="icon" type="image\/svg\+xml" href="\/favicon\.svg" \/>/)
  assert.equal(existsSync(new URL('../public/favicon.svg', import.meta.url)), true)
})
