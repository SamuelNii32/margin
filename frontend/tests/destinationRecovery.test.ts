import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { routeFromLocation } from '../src/navigation.ts'

const app = readFileSync(new URL('../src/App.tsx', import.meta.url), 'utf8')
const overview = readFileSync(new URL('../src/components/BookOverview.tsx', import.meta.url), 'utf8')
const vocabulary = readFileSync(new URL('../src/components/VocabularyNotes.tsx', import.meta.url), 'utf8')

test('a fresh invited account opens the library route', () => {
  assert.deepEqual(routeFromLocation('/'), { name: 'library' })
})

test('inaccessible saved book destinations expose a direct account-safe library recovery', () => {
  assert.match(app, /DestinationState[\s\S]*navigate\(\{ name: 'library' \}, true\)[\s\S]*My books/)
  assert.match(overview, /if \(!book\)[\s\S]*onClick=\{onRecover\}[\s\S]*My books[\s\S]*role=\{error \? 'alert' : 'status'\}/)
  assert.match(vocabulary, /if \(!book\)[\s\S]*onClick=\{onBooks\}[\s\S]*My books[\s\S]*role=\{error \? 'alert' : 'status'\}/)
})

test('account changes still remount destinations instead of retaining protected component state', () => {
  assert.match(app, /<BookOverview key=\{accountId\}/)
  assert.match(app, /<BookDestination key=\{accountId\}/)
  assert.match(app, /<VocabularyNotes key=\{accountId\}/)
})
