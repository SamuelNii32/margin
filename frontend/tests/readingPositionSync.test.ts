import assert from 'node:assert/strict'
import test from 'node:test'
import { createReadingPositionCoordinator } from '../src/readingPositionCoordinator.ts'
import type { ReadingPosition } from '../src/types.ts'

const position = (paragraphId: string, updatedAt: string): ReadingPosition => ({ paragraphId, readingOrder: 0, textOffset: 0, updatedAt })

test('same-tab saves are serialized and carry the successful server version across reader mounts', async () => {
  let releaseFirst!: (value: ReadingPosition) => void
  const firstResult = new Promise<ReadingPosition>(resolve => { releaseFirst = resolve })
  const calls: Array<{ paragraphId: string; expected?: string }> = []
  const coordinator = createReadingPositionCoordinator(async (_bookId, paragraphId, _offset, expected) => {
    calls.push({ paragraphId, expected })
    if (calls.length === 1) return firstResult
    return position(paragraphId, 'v2')
  })

  const first = coordinator.save('book', 'section-1', 0, 'v0')
  const second = coordinator.save('book', 'section-2', 0, 'v0')
  await Promise.resolve()
  assert.deepEqual(calls, [{ paragraphId: 'section-1', expected: 'v0' }])

  releaseFirst(position('section-1', 'v1'))
  await Promise.all([first, second])
  assert.deepEqual(calls, [
    { paragraphId: 'section-1', expected: 'v0' },
    { paragraphId: 'section-2', expected: 'v1' },
  ])
  assert.equal(coordinator.recognizes('book', position('anything', 'v2')), true)
})

test('a genuine conflict blocks queued automatic writes until an explicit resolution', async () => {
  const remote = position('remote', 'remote-v1')
  const calls: Array<{ paragraphId: string; expected?: string }> = []
  let conflictOnce = true
  const coordinator = createReadingPositionCoordinator(async (_bookId, paragraphId, _offset, expected) => {
    calls.push({ paragraphId, expected })
    if (conflictOnce) { conflictOnce = false; throw Object.assign(new Error('conflict'), { status: 409, current: remote }) }
    return position(paragraphId, 'resolved-v2')
  })

  await assert.rejects(coordinator.save('book', 'local-1', 0, 'base-v0'), error => (error as { status?: number }).status === 409)
  await assert.rejects(coordinator.save('book', 'local-2', 0, 'base-v0'), error => (error as { status?: number }).status === 409)
  assert.equal(calls.length, 1)

  const resolved = await coordinator.resolve('book', 'local-2', 0, remote.updatedAt)
  assert.equal(resolved.updatedAt, 'resolved-v2')
  assert.deepEqual(calls[1], { paragraphId: 'local-2', expected: 'remote-v1' })
})
