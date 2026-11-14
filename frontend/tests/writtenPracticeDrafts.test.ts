import assert from 'node:assert/strict'
import test from 'node:test'
import { completeWrittenDraft, readWrittenDraft, saveWrittenDraft, writtenDraftStorageKey } from '../src/writtenPracticeDrafts.ts'

const storage = () => {
  const values = new Map<string, string>()
  return {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => { values.set(key, value) },
    removeItem: (key: string) => { values.delete(key) },
    values,
  }
}

test('written drafts survive component exit and reload without a provider request', () => {
  const device = storage()
  saveWrittenDraft(device, 'owner-a', 'book', 'session', 'item', { meaning: 'A saved meaning', sentence: 'A saved sentence.' })

  const reloaded = readWrittenDraft(device, 'owner-a', 'book', 'session', 'item')

  assert.deepEqual(reloaded, { meaning: 'A saved meaning', sentence: 'A saved sentence.' })
  assert.equal(completeWrittenDraft(reloaded), true)
  assert.equal(device.values.size, 1)
})

test('invalid device draft is removed and drafts are isolated by account, book, session, and item', () => {
  const device = storage()
  const key = writtenDraftStorageKey('owner-a', 'book', 'session', 'item')
  device.setItem(key, '{broken')
  assert.equal(readWrittenDraft(device, 'owner-a', 'book', 'session', 'item'), undefined)
  assert.equal(device.values.has(key), false)
  assert.notEqual(key, writtenDraftStorageKey('owner-a', 'book', 'other-session', 'item'))
  assert.notEqual(key, writtenDraftStorageKey('owner-b', 'book', 'session', 'item'))
})
