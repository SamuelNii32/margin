import assert from 'node:assert/strict'
import test from 'node:test'
import { normalizePdfPage } from '../src/pdfNavigation.ts'

test('page references open at the requested source page', () => {
  assert.equal(normalizePdfPage(173, 256), 173)
})

test('source preview navigation stays inside the PDF', () => {
  assert.equal(normalizePdfPage(0, 256), 1)
  assert.equal(normalizePdfPage(999, 256), 256)
  assert.equal(normalizePdfPage(Number.NaN, 256), 1)
})
