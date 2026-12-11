import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { arrangeWritingCorrections } from '../src/chapterReviewCorrections.ts'
import type { ChapterReviewWritingCorrection } from '../src/types.ts'

const correction = (original: string, replacement: string, startOffset: number, categoryReason = 'Plain explanation.'): ChapterReviewWritingCorrection => ({
  original, correction: replacement, explanation: categoryReason, startOffset, endOffset: startOffset + original.length,
})

test('anchors the selected repeated occurrence without marking another occurrence', () => {
  const text = 'concious choices become concious habits'
  const second = text.lastIndexOf('concious')
  const result = arrangeWritingCorrections(text, [correction('concious', 'conscious', second)], [])
  assert.equal(result.segments.filter(item => item.correction).length, 1)
  assert.equal(result.segments.find(item => item.correction)?.correction?.startOffset, second)
  assert.equal(result.segments.map(item => item.text).join(''), text)
})

test('uses UTF-16 offsets for Unicode and preserves punctuation exactly', () => {
  const text = '💡 “concious,” choices'
  const start = text.indexOf('concious')
  const result = arrangeWritingCorrections(text, [correction('concious', 'conscious', start)], [])
  assert.equal(result.unanchored.length, 0)
  assert.equal(result.segments.map(item => item.text).join(''), text)
})

test('keeps overlapping and unreliable corrections in the accessible fallback list', () => {
  const text = 'The redesign cut offs unnecessary time.'
  const start = text.indexOf('cut offs')
  const spelling = correction('offs', 'off', start + 4)
  const grammar = correction('cut offs', 'cuts out', start)
  const invalid = { ...correction('redesign', 're-design', 0), startOffset: 99, endOffset: 107 }
  const result = arrangeWritingCorrections(text, [spelling, invalid], [grammar])
  assert.equal(result.segments.filter(item => item.correction).length, 0)
  assert.deepEqual(result.unanchored.map(item => item.category), ['spelling', 'spelling', 'grammar'])
  assert.equal(result.segments.map(item => item.text).join(''), text)
})

test('no-error answers render unchanged with no correction controls', () => {
  const text = 'The response is clear and complete.'
  const result = arrangeWritingCorrections(text, [], [])
  assert.deepEqual(result.segments, [{ text }])
  assert.deepEqual(result.unanchored, [])
})

test('correction viewing remains local UI state with keyboard dismissal and no API call', () => {
  const component = readFileSync(new URL('../src/components/ChapterReviewFeedback.tsx', import.meta.url), 'utf8')
  assert.match(component, /aria-haspopup="dialog"/)
  assert.match(component, /event\.key === 'Escape'/)
  assert.match(component, /aria-label="Close correction"/)
  assert.doesNotMatch(component, /from ['"]\.\.\/api|fetch\(/)
})
