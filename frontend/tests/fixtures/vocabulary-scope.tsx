import React, { useState } from 'react'
import { createRoot } from 'react-dom/client'
import '../../src/styles.css'
import './vocabulary-scope.css'
import { VocabularyScopeControls } from '../../src/components/VocabularyScopeControls'
import { allVocabularyScope, eligibleVocabularySenseCount, notesInVocabularyScope, vocabularyScopeError, type VocabularyScopeSelection } from '../../src/vocabularyScope'
import type { BookDetail, Chapter, VocabularyNote } from '../../src/types'

const chapter = (id: string, order: number, title: string, kind: Chapter['kind'], start: number): Chapter => ({
  id, order, title, kind, isFrontMatter: kind === 'frontMatter', hierarchyLevel: kind === 'chapter' ? 1 : 0,
  startParagraphId: `paragraph-${id}`, startReadingOrder: start, endReadingOrder: start + 9,
  startPage: order * 10 + 1, endPage: order * 10 + 10, openingPreview: '', endingPreview: '',
})
const book = {
  id: 'fixture-book', title: 'A deliberately long book title for testing vocabulary controls on narrow screens',
  originalFileName: 'fixture.pdf', pageCount: 90, status: 'ready', error: null, hasCustomReadingMap: true,
  contentsOrigin: 'manual', chapters: [
    chapter('opening', 0, 'Preface and opening pages', 'frontMatter', 0),
    chapter('part', 1, 'Part One: Foundations for durable change', 'part', 10),
    chapter('chapter-two', 2, 'Chapter Two: A long saved section title that must wrap without causing horizontal overflow', 'chapter', 20),
    chapter('chapter-three', 3, 'Chapter Three: Practice and reflection', 'chapter', 30),
    chapter('appendix', 4, 'Appendix and reference notes', 'backMatter', 40),
  ],
} as BookDetail

const note = (id: string, readingOrder: number, selectedText: string, contextualMeaning: string): VocabularyNote => ({
  id, bookId: book.id, paragraphId: `paragraph-${readingOrder}`, startOffset: 0, endOffset: selectedText.length,
  selectedText, originalSentence: '', contextualMeaning, plainEnglishExplanation: contextualMeaning, examples: [],
  sourcePage: Math.floor(readingOrder / 10) * 10 + 4, sectionTitle: '', sectionKind: 'chapter', contentsOrigin: 'manual',
  sectionOrder: 0, readingOrder, createdAt: '2026-12-23T00:00:00Z',
})
const notes = [
  note('n1', 3, 'orientation', 'a helpful introduction'),
  note('n2', 21, 'deliberate practice', 'focused practice designed to improve one skill'),
  note('n3', 22, 'context clue', 'nearby text that helps explain a word'),
  note('n4', 23, 'margin', 'the blank edge around a page'),
  note('n5', 31, 'margin', 'room or freedom to act'),
]
const resumedTargets = ['deliberate practice', 'context clue', 'margin']

function Fixture() {
  const [screen, setScreen] = useState<'notes' | 'setup' | 'session'>('notes')
  const [notesScope, setNotesScope] = useState<VocabularyScopeSelection>({ ...allVocabularyScope(), mode: 'range', startSectionId: 'part', endSectionId: 'chapter-three' })
  const [practiceScope, setPracticeScope] = useState<VocabularyScopeSelection>({ ...allVocabularyScope(), mode: 'range', startSectionId: 'chapter-two', endSectionId: 'chapter-three' })
  const [networkError, setNetworkError] = useState(false)
  const visibleNotes = notesInVocabularyScope(notes, book, notesScope)
  const scopedPracticeNotes = notesInVocabularyScope(notes, book, practiceScope)
  const practiceError = vocabularyScopeError(book, practiceScope)
  const eligibleCount = eligibleVocabularySenseCount(scopedPracticeNotes)

  return <div className="shell vocabulary-notes-screen">
    <header className="sub-header overview-header"><button className="back">← Back</button><span className="wordmark">Margin</span><span /></header>
    <nav className="fixture-nav" aria-label="Vocabulary journey">
      <button aria-current={screen === 'notes' ? 'page' : undefined} onClick={() => setScreen('notes')}>Notes</button>
      <button aria-current={screen === 'setup' ? 'page' : undefined} onClick={() => setScreen('setup')}>Practice setup</button>
      <button aria-current={screen === 'session' ? 'page' : undefined} onClick={() => setScreen('session')}>Resume</button>
    </nav>
    <main className="vocabulary-fixture-grid">
      {screen === 'notes' && <section className="vocabulary-notes-page fixture-page" data-screen="notes">
        <div className="notes-heading"><p className="eyebrow">{book.title}</p><div className="notes-title-row"><div><h1>Vocabulary notes</h1><p>Only expressions you explicitly asked Margin to explain appear here.</p></div><button className="primary">Start practice</button></div></div>
        <div className="notes-tools"><label className="notes-search">Search saved words<input type="search" placeholder="Search words or phrases" /></label><VocabularyScopeControls book={book} idPrefix="fixture-notes" value={notesScope} onChange={setNotesScope} legend="Show notes from" /><p className="notes-match-count" aria-live="polite"><strong>{visibleNotes.length}</strong> matching saved {visibleNotes.length === 1 ? 'word' : 'words'}</p></div>
        {visibleNotes.length === 0
          ? <div className="scope-status"><strong>No saved vocabulary in this scope</strong><p>Choose another section or save a word while reading.</p></div>
          : <section className="notes-group"><h2>Chapter Two: A long saved section title that must wrap naturally without hiding the section type</h2><div className="note-list">{visibleNotes.map(item => <article className="vocabulary-note" key={item.id}><button className="note-toggle"><span className="note-word">{item.selectedText}</span><span className="note-meaning">{item.contextualMeaning}</span><span className="note-page">PDF p. {item.sourcePage}</span><span className="note-toggle-label">Show details</span></button></article>)}</div></section>}
      </section>}
      {screen === 'setup' && <section className="practice-page practice-setup-view fixture-page" data-screen="setup"><div className="practice-setup">
        <div><p className="eyebrow">Optional practice</p><h1>Choose what to practise</h1><p>Margin uses only explanations you explicitly saved.</p></div>
        <VocabularyScopeControls book={book} idPrefix="fixture-practice" value={practiceScope} onChange={value => { setNetworkError(false); setPracticeScope(value) }} legend="Practise vocabulary from" />
        {practiceError && <div className="scope-status is-error" role="alert"><strong>Check this scope</strong><p>{practiceError}</p></div>}
        {networkError && <div className="scope-status is-error" role="alert"><strong>Eligible vocabulary unavailable</strong><p>Margin could not check this scope. Your selection is still here.</p><button className="secondary-button" onClick={() => setNetworkError(false)}>Check again</button></div>}
        <fieldset><legend>Practice mode</legend><label><input type="radio" defaultChecked /> Write and explain</label><label><input type="radio" /> Quick quiz</label></fieldset>
        {!practiceError && !networkError && <div className="scope-status" role="status"><strong>{eligibleCount} eligible {eligibleCount === 1 ? 'word/sense' : 'words/senses'}</strong><p>{eligibleCount === 0 ? 'Save vocabulary in this scope before starting practice.' : `This session will use ${Math.min(3, eligibleCount)}. It will not fill a shortfall from outside this scope.`}</p></div>}
        <div className="fixture-state-actions"><button className="text-button" onClick={() => { setNetworkError(false); setPracticeScope({ mode: 'range', sectionId: '', startSectionId: 'chapter-three', endSectionId: 'chapter-two' }) }}>Show reversed range</button><button className="text-button" onClick={() => { setNetworkError(false); setPracticeScope({ mode: 'section', sectionId: 'appendix', startSectionId: '', endSectionId: '' }) }}>Show empty scope</button><button className="text-button" onClick={() => setNetworkError(true)}>Show network error</button></div>
        <div className="practice-actions"><button className="text-button">Cancel</button><button className="primary" disabled={Boolean(practiceError) || networkError || eligibleCount === 0}>Start practice</button></div>
      </div></section>}
      {screen === 'session' && <section className="practice-page fixture-page" data-screen="session"><div className="practice-setup"><p className="eyebrow">Saved practice</p><h1>Resume Write and explain</h1><div className="scope-status"><strong>3 saved targets in their original order</strong><p>Changing today’s filters does not replace a saved session.</p></div><ol className="fixture-targets">{resumedTargets.map(target => <li key={target}>{target}</li>)}</ol><button className="primary">Resume practice</button><div className="scope-status is-error"><strong>Saved practice is still available</strong><p>If loading is interrupted, Margin keeps the account-scoped resume reference and drafts.</p><button className="secondary-button">Check saved practice</button></div></div></section>}
    </main>
  </div>
}

createRoot(document.getElementById('root')!).render(<Fixture />)
