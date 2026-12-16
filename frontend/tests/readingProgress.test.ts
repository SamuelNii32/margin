import assert from 'node:assert/strict'
import test from 'node:test'
import { migrateLegacyStoredProgress, progressKey, readLegacyStoredProgress, readStoredProgress, requiresChapterReview, resumeTarget, startChapter, writeStoredProgress } from '../src/readingProgress.ts'
import type { BookDetail, Chapter, ReadingPosition } from '../src/types.ts'

const chapter = (id: string, title: string, kind: Chapter['kind'], start: number, end: number): Chapter => ({
  id, order: start, title, kind, isFrontMatter: kind === 'frontMatter', hierarchyLevel: 0,
  startParagraphId: `${id}-start`, startReadingOrder: start, endReadingOrder: end,
  startPage: start + 1, endPage: end + 1, openingPreview: '', endingPreview: '',
})

const book = (chapters: Chapter[], hasCustomReadingMap = true, position?: ReadingPosition): BookDetail => ({
  id: 'book', title: 'Fixture', originalFileName: 'fixture.pdf', pageCount: 20, status: 'ready',
  hasCustomReadingMap, chapters, position,
})

const position = (paragraphId: string, readingOrder: number, updatedAt = '2026-10-17T12:00:00Z'): ReadingPosition => ({
  paragraphId, readingOrder, textOffset: 4, updatedAt,
})

test('first open starts at an identified introduction, otherwise the first learning chapter', () => {
  const opening = chapter('opening', 'Copyright', 'frontMatter', 0, 2)
  const intro = chapter('intro', 'Introduction', 'frontMatter', 3, 8)
  const first = chapter('one', 'First idea', 'chapter', 9, 20)
  assert.equal(startChapter(book([opening, intro, first]))?.id, 'intro')
  assert.equal(startChapter(book([opening, first]))?.id, 'one')
})

test('opening pages, introductions, and part headings do not create a review requirement', () => {
  const opening = chapter('opening', 'Copyright', 'frontMatter', 0, 1)
  const intro = chapter('intro', 'Introduction: Why habits matter', 'chapter', 2, 4)
  const part = chapter('part', 'Part One', 'part', 5, 5)
  const first = chapter('one', 'The fundamentals', 'chapter', 6, 12)
  assert.equal(startChapter(book([opening, intro, part, first]))?.id, 'intro')
  assert.deepEqual([opening, intro, part, first].map(requiresChapterReview), [false, false, false, true])
})

test('continuous reading starts with the readable fallback', () => {
  const fallback = chapter('full', 'Full book', 'chapter', 0, 80)
  assert.equal(startChapter(book([fallback], false))?.id, 'full')
})

test('continue resolves a stable paragraph into the current chapter after contents change', () => {
  const saved = position('stable-paragraph', 25)
  const changedContents = book([
    chapter('new-a', 'Opening', 'frontMatter', 0, 9),
    chapter('new-b', 'Revised boundary', 'chapter', 10, 39),
    chapter('new-c', 'Later', 'chapter', 40, 60),
  ], true, saved)
  const target = resumeTarget(changedContents, undefined)
  assert.equal(target?.chapter.id, 'new-b')
  assert.equal(target?.position.paragraphId, 'stable-paragraph')
})

test('newer unsynced local progress wins while older local progress does not override the server', () => {
  const section = chapter('one', 'One', 'chapter', 0, 50)
  const server = position('server', 10, '2026-10-17T12:00:00Z')
  const newerLocal = position('local-new', 30, '2026-10-17T12:05:00Z')
  const olderLocal = position('local-old', 4, '2026-10-17T11:55:00Z')
  assert.equal(resumeTarget(book([section], true, server), { position: newerLocal, serverUpdatedAt: server.updatedAt })?.position.paragraphId, 'local-new')
  assert.equal(resumeTarget(book([section], true, server), { position: olderLocal, serverUpdatedAt: olderLocal.updatedAt })?.position.paragraphId, 'server')
})

test('an unsynced local draft survives clock skew and detects a changed server base', () => {
  const section = chapter('one', 'One', 'chapter', 0, 50)
  const server = position('server-new', 10, '2026-10-17T12:10:00Z')
  const local = position('local-behind-clock', 30, '2026-10-17T11:55:00Z')
  const target = resumeTarget(book([section], true, server), { position: local, serverUpdatedAt: '2026-10-17T12:00:00Z' })
  assert.equal(target?.position.paragraphId, 'local-behind-clock')
  assert.equal(target?.conflicted, true)
})

test('a conflict preserves the local draft and invalid positions are ignored', () => {
  const section = chapter('one', 'One', 'chapter', 0, 20)
  const remote = position('remote', 8, '2026-10-17T12:10:00Z')
  const local = position('local', 15, '2026-10-17T12:05:00Z')
  const conflicted = resumeTarget(book([section], true, remote), { position: local, serverUpdatedAt: '2026-10-17T12:00:00Z', conflict: remote })
  assert.equal(conflicted?.position.paragraphId, 'local')
  assert.equal(conflicted?.conflicted, true)
  assert.equal(resumeTarget(book([section], true, position('missing', 100))), undefined)
})

test('legacy local progress remains available for paragraph-location migration', () => {
  const values = new Map<string, string>()
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => values.set(key, value),
  } })
  values.set('margin:position:owner:legacy', JSON.stringify({ paragraphId: 'stable-legacy-id', textOffset: 12, updatedAt: '2026-10-17T12:03:00Z' }))
  assert.deepEqual(readLegacyStoredProgress('owner', 'legacy')?.position, { paragraphId: 'stable-legacy-id', textOffset: 12, updatedAt: '2026-10-17T12:03:00Z' })
})

test('device reading progress is isolated by account even for the same book route', () => {
  const values = new Map<string, string>()
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => values.set(key, value),
  } })
  const ownerProgress = { position: position('owner-place', 4), serverUpdatedAt: '2026-10-17T12:00:00Z' }
  const friendProgress = { position: position('friend-place', 9), serverUpdatedAt: '2026-10-17T12:00:00Z' }
  writeStoredProgress('owner-account', 'shared-route', ownerProgress)
  writeStoredProgress('friend-account', 'shared-route', friendProgress)

  assert.notEqual(progressKey('owner-account', 'shared-route'), progressKey('friend-account', 'shared-route'))
  assert.equal(readStoredProgress('owner-account', 'shared-route')?.position.paragraphId, 'owner-place')
  assert.equal(readStoredProgress('friend-account', 'shared-route')?.position.paragraphId, 'friend-place')
})

test('legacy unscoped progress is attributed only after an owned book is opened', () => {
  const values = new Map<string, string>()
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => values.set(key, value),
    removeItem: (key: string) => values.delete(key),
  } })
  values.set('margin:position:owned-book', JSON.stringify({ position: position('legacy-place', 3) }))

  migrateLegacyStoredProgress('confirmed-owner', 'owned-book')

  assert.equal(values.has('margin:position:owned-book'), false)
  assert.equal(readStoredProgress('confirmed-owner', 'owned-book')?.position.paragraphId, 'legacy-place')
  assert.equal(readStoredProgress('different-account', 'owned-book'), undefined)
})
