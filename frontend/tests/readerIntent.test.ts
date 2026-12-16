import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const reader = readFileSync(new URL('../src/components/Reader.tsx', import.meta.url), 'utf8')
const overview = readFileSync(new URL('../src/components/BookOverview.tsx', import.meta.url), 'utf8')
const app = readFileSync(new URL('../src/App.tsx', import.meta.url), 'utf8')

test('overview exposes explicit start, continue, and chapter intents', () => {
  assert.match(overview, /resume \? 'Continue reading' : 'Start reading'/)
  assert.match(overview, /onRead\(book, resume\.chapter, 'continue', resume\.position\)/)
  assert.match(overview, /onRead\(book, start, 'start'\)/)
  assert.match(overview, /onRead\(book, chapter, 'chapter'\)/)
  assert.match(overview, /readLegacyStoredProgress\(accountId, bookId\)[\s\S]*getParagraphLocation\(bookId, legacy\.position\.paragraphId\)[\s\S]*readingOrder: location\.readingOrder/)
})

test('reader restores a valid server or device continue position', () => {
  assert.match(reader, /intent === 'continue' \? resolveResumePosition\(result\.position, stored\)\?\.position : undefined/)
  assert.match(app, /resolvedResume = route\.name === 'reader' && route\.intent === 'continue' \? resumeTarget\(book, readStoredProgress\(accountId, book\.id\)\)/)
  assert.match(app, /const chapter = resolvedResume\?\.chapter \?\? routedChapter/)
  assert.match(reader, /result\.paragraphs\.some\(paragraph => paragraph\.id === requested\.paragraphId/)
  assert.doesNotMatch(reader, /const position = result\.position \?\? local/)
  assert.match(reader, /document\.documentElement\.style\.scrollBehavior = 'auto'[\s\S]*window\.scrollTo/)
})

test('scroll and page exit synchronously preserve local progress before server debounce', () => {
  const scroll = reader.match(/const onScroll = \(\) => \{([\s\S]*?)window\.clearTimeout\(saveTimer\.current\)/)?.[1] ?? ''
  assert.match(scroll, /const latest = visiblePosition\(\)[\s\S]*stagePosition\(latest\)/)
  assert.match(reader, /const stagePosition = \(position: ReadingPosition\)[\s\S]*writeStoredProgress/)
  assert.match(reader, /window\.addEventListener\('pagehide', persistBeforeExit\)/)
  assert.match(reader, /return \(\) => \{[\s\S]*persistBeforeExit\(\)[\s\S]*removeEventListener\('pagehide'/)
})

test('explicit contents chapter routes still commit the chosen chapter start', () => {
  assert.match(overview, /onRead\(book, chapter, 'chapter'\)/)
  assert.match(reader, /\(intent === 'start' \|\| intent === 'chapter'\) && opening/)
  assert.doesNotMatch(app, /route\.intent === 'chapter'[\s\S]*resumeTarget/)
})

test('successfully opening a section commits its beginning without relying on a scroll event', () => {
  assert.match(reader, /\(intent === 'start' \|\| intent === 'chapter'\) && opening/)
  assert.match(reader, /queuePosition\(\{ paragraphId: opening\.id, readingOrder: opening\.readingOrder, textOffset: 0/)
  assert.match(reader, /storageStillMatches[\s\S]*stored\.position\.updatedAt === saving\.updatedAt[\s\S]*writeStoredProgress/)
  assert.match(reader, /let flushNewerDraft = false[\s\S]*else flushNewerDraft = true[\s\S]*if \(!conflictPosition\.current && flushNewerDraft\) void flushDraft\(\)/)
})

test('loading, restoration, and PDF preview suppress progress writes', () => {
  assert.match(reader, /progressSuppressed\.current = true/)
  assert.match(reader, /if \(progressSuppressed\.current \|\| previewOpen\.current \|\| vocabularyBlocksProgress\.current \|\| conflictPosition\.current\) return/)
  assert.match(reader, /const openPreview = \(page: number\) => \{[\s\S]*previewOpen\.current = true/)
  assert.match(reader, /const closePreview = \(\) => \{[\s\S]*previewOpen\.current = false/)
})

test('a server conflict is retained locally and requires an explicit choice', () => {
  assert.match(reader, /reason instanceof ApiError && reason\.status === 409 && reason\.current/)
  assert.match(reader, /writeStoredProgress\([\s\S]*conflict: reason\.current/)
  assert.match(reader, />Use saved progress<\/button>/)
  assert.match(reader, />Keep this device’s place<\/button>/)
  assert.match(reader, /Your reading position has changed since this view was loaded\./)
  assert.doesNotMatch(reader, /changed on another device/)
})

test('reader mounts wait for prior same-tab saves before loading a new section', () => {
  assert.match(reader, /readingPositionSyncFor\(accountId\)/)
  assert.match(reader, /readingPositionSync\.wait\(book\.id\)\.then\(\(\) => getReader/)
  assert.match(reader, /readingPositionSync\.save\(book\.id, saving\.paragraphId/)
  assert.match(reader, /readingPositionSync\.resolve\(book\.id, local\.paragraphId/)
  assert.match(reader, /readingPositionSync\.recognizes\(book\.id, result\.position\)/)
})
