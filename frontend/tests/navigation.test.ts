import assert from 'node:assert/strict'
import test from 'node:test'
import { routeFromLocation, routeUrl, type AppRoute } from '../src/navigation.ts'

const bookId = '11111111-1111-1111-1111-111111111111'
const chapterId = '22222222-2222-2222-2222-222222222222'

test('stable routes round-trip for reload and history navigation', () => {
  const routes: AppRoute[] = [
    { name: 'library' },
    { name: 'book', bookId },
    { name: 'reader', bookId, chapterId, intent: 'continue' },
    { name: 'review', bookId, chapterId },
    { name: 'vocabulary', bookId, returnChapterId: chapterId },
  ]
  for (const route of routes) {
    const url = new URL(routeUrl(route), 'https://margin.test')
    assert.deepEqual(routeFromLocation(url.pathname, url.search), route)
  }
})

test('missing or malformed destinations fail safely to the library', () => {
  assert.deepEqual(routeFromLocation('/books/not-an-id/chapters/missing/read'), { name: 'library' })
  assert.deepEqual(routeFromLocation('/deleted/path'), { name: 'library' })
})
