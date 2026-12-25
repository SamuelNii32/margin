import assert from 'node:assert/strict'
import test from 'node:test'
import type { BookDetail, Chapter, VocabularyNote } from '../src/types.ts'
import { allVocabularyScope, eligibleVocabularySenseCount, notesInVocabularyScope, orderedVocabularySections, sectionOptionLabel, vocabularyScopeError, vocabularyScopeRequest } from '../src/vocabularyScope.ts'

const section = (id: string, order: number, start: number, end: number, title: string, kind: Chapter['kind'] = 'chapter'): Chapter => ({
  id, order, title, kind, isFrontMatter: kind === 'frontMatter', hierarchyLevel: 0, startParagraphId: `${id}-paragraph`,
  startReadingOrder: start, endReadingOrder: end, startPage: order + 1, endPage: order + 1, openingPreview: '', endingPreview: '',
})
const chapters = [section('front', 0, 0, 4, 'Opening pages', 'frontMatter'), section('two', 1, 5, 9, 'A long section title that wraps'), section('three', 2, 10, 14, 'Third')]
const book = { id: 'book', chapters } as BookDetail
const note = (id: string, readingOrder: number, selectedText: string, contextualMeaning: string): VocabularyNote => ({
  id, bookId: 'book', paragraphId: `p-${readingOrder}`, startOffset: 0, endOffset: selectedText.length, selectedText,
  originalSentence: '', contextualMeaning, plainEnglishExplanation: '', examples: [], sourcePage: 1, sectionTitle: '',
  sectionKind: 'chapter', contentsOrigin: 'detected', sectionOrder: 0, readingOrder, createdAt: '',
})
const notes = [note('a', 3, 'bank', 'river edge'), note('b', 6, 'bank', 'river edge'), note('c', 7, 'bank', 'financial institution'), note('d', 12, 'calm', 'peaceful')]

test('scope options retain saved order and readable section types', () => {
  assert.deepEqual(orderedVocabularySections({ ...book, chapters: [...chapters].reverse() } as BookDetail).map(value => value.id), ['front', 'two', 'three'])
  assert.equal(sectionOptionLabel(chapters[0]), 'Front matter — Opening pages')
})

test('inclusive ranges use paragraph anchors, including notes without a section id', () => {
  const selection = { mode: 'range' as const, sectionId: '', startSectionId: 'front', endSectionId: 'two' }
  assert.deepEqual(notesInVocabularyScope(notes, book, selection).map(value => value.id), ['a', 'b', 'c'])
  assert.equal(eligibleVocabularySenseCount(notesInVocabularyScope(notes, book, selection)), 2)
  assert.deepEqual(vocabularyScopeRequest(selection), { startSectionId: 'front', endSectionId: 'two' })
})

test('reversed and missing ranges are rejected while all-book remains valid', () => {
  assert.equal(vocabularyScopeError(book, { mode: 'range', sectionId: '', startSectionId: 'three', endSectionId: 'two' }), 'The From section must come before or match the Through section.')
  assert.equal(vocabularyScopeError(book, { mode: 'section', sectionId: 'removed', startSectionId: '', endSectionId: '' }), 'Choose a saved reading section.')
  assert.equal(vocabularyScopeError(book, allVocabularyScope()), undefined)
})
