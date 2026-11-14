import assert from 'node:assert/strict'
import test from 'node:test'
import { normalizeBookStatus } from '../src/bookStatus.ts'

test('accepts the explicit lowercase API status contract', () => {
  assert.equal(normalizeBookStatus('pending'), 'pending')
  assert.equal(normalizeBookStatus('processing'), 'processing')
  assert.equal(normalizeBookStatus('ready'), 'ready')
  assert.equal(normalizeBookStatus('failed'), 'failed')
})

test('legacy numeric, missing, and unrecognized statuses become unknown', () => {
  assert.equal(normalizeBookStatus(2), 'unknown')
  assert.equal(normalizeBookStatus(undefined), 'unknown')
  assert.equal(normalizeBookStatus('Ready'), 'unknown')
  assert.equal(normalizeBookStatus('archived'), 'unknown')
})
