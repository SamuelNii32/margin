import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const library = readFileSync(new URL('../src/components/Library.tsx', import.meta.url), 'utf8')

test('library uses compact metadata rows with an explicit resume action', () => {
  assert.match(library, /className="book-list"/)
  assert.match(library, /className="book-row"/)
  assert.match(library, /book\.originalFileName/)
  assert.match(library, /book\.pageCount/)
  assert.match(library, /aria-label=\{`Resume \$\{book\.title\}`\}>Resume<\/button>/)
  assert.doesNotMatch(library, /className="cover"|className="book-grid"/)
})

test('add book remains the upload form primary action', () => {
  assert.match(library, /<form className="upload-card"[\s\S]*className="primary"[\s\S]*'Add book'/)
})
