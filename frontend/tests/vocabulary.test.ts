import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { normalizeSelectionOffsets, validateSelectionText } from '../src/selectionAnchor.ts'
import { isRectVisible, positionSelectionAction, positionVocabularyCard, selectionActionPresentation, vocabularyPresentation, wideReaderLayout, wideReaderLayoutBreakpoint, wideReaderLayoutWidth } from '../src/selectionPosition.ts'
import { createVocabularyRequestGate } from '../src/vocabularyRequestGate.ts'
import { cardWheelDecision } from '../src/panelScroll.ts'
import { readingPlaceCueDuration, readingPlaceCueParts } from '../src/readingPlaceCue.ts'
import type { TextSelectionAnchor } from '../src/types.ts'

const reader = readFileSync(new URL('../src/components/Reader.tsx', import.meta.url), 'utf8')
const panel = readFileSync(new URL('../src/components/VocabularyPanel.tsx', import.meta.url), 'utf8')
const notes = readFileSync(new URL('../src/components/VocabularyNotes.tsx', import.meta.url), 'utf8')
const api = readFileSync(new URL('../src/api.ts', import.meta.url), 'utf8')
const css = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')

const cue = (paragraphId: string, startOffset: number, selectedText: string): TextSelectionAnchor => ({
  paragraphId, startOffset, endOffset: startOffset + selectedText.length, selectedText, pageNumber: 1,
  rect: { left: 0, right: 1, top: 0, bottom: 1, width: 1, height: 1 },
})

test('selection limits preserve apostrophes, hyphens, punctuation, and unicode', () => {
  assert.equal(validateSelectionText('author’s co‑operative'), undefined)
  assert.equal(validateSelectionText('“café”'), undefined)
  assert.match(validateSelectionText(Array.from({ length: 13 }, (_, index) => `word${index}`).join(' ')) ?? '', /12 words/)
  assert.match(validateSelectionText('a'.repeat(161)) ?? '', /160 characters/)
  assert.match(validateSelectionText('— …') ?? '', /letters or numbers/)
})

test('partial endpoint words expand without changing valid terms', () => {
  assert.deepEqual(normalizeSelectionOffsets('lasting success matters', 8, 11), {
    startOffset: 8, endOffset: 15, selectedText: 'success', expandedFrom: 'suc',
  })
  assert.deepEqual(normalizeSelectionOffsets("an author's well-being", 3, 11), {
    startOffset: 3, endOffset: 11, selectedText: "author's", expandedFrom: undefined,
  })
  assert.deepEqual(normalizeSelectionOffsets('find durable progress here', 7, 18), {
    startOffset: 5, endOffset: 21, selectedText: 'durable progress', expandedFrom: 'rable progr',
  })
})

test('reading-place cues preserve one exact repeated occurrence and wrapped phrases', () => {
  const repeated = 'Practice becomes durable when practice is deliberate.'
  assert.deepEqual(readingPlaceCueParts(repeated, 'repeated', cue('repeated', 30, 'practice')), {
    before: 'Practice becomes durable when ', selected: 'practice', after: ' is deliberate.',
  })
  const phrase = 'A multi-word phrase can wrap naturally without losing its source offsets.'
  assert.deepEqual(readingPlaceCueParts(phrase, 'phrase', cue('phrase', 2, 'multi-word phrase')), {
    before: 'A ', selected: 'multi-word phrase', after: ' can wrap naturally without losing its source offsets.',
  })
  assert.equal(readingPlaceCueParts(phrase, 'another-paragraph', cue('phrase', 2, 'multi-word phrase')), undefined)
  assert.equal(readingPlaceCueParts(phrase, 'phrase', cue('phrase', 2, 'different phrase')), undefined)
  assert.equal(readingPlaceCueDuration(false), 1800)
  assert.equal(readingPlaceCueDuration(true), 900)
})

test('context action clamps while the desktop card prefers margins then clears the selection vertically', () => {
  assert.equal(selectionActionPresentation(390, false), 'bar')
  assert.equal(selectionActionPresentation(760, false), 'bar')
  assert.equal(selectionActionPresentation(1365, true), 'bar')
  assert.equal(selectionActionPresentation(1365, false), 'floating')
  assert.equal(vocabularyPresentation(599), 'sheet')
  assert.equal(vocabularyPresentation(600), 'card')
  assert.equal(vocabularyPresentation(1187), 'card')
  assert.equal(vocabularyPresentation(1188), 'side')
  assert.equal(wideReaderLayoutWidth, 1124)
  assert.equal(wideReaderLayoutBreakpoint, 1188)
  const rect = { left: 4, right: 54, top: 82, bottom: 104, width: 50, height: 22 }
  assert.deepEqual(positionSelectionAction(rect, { width: 90, height: 32 }, { width: 320, height: 500 }, 76),
    { left: 10, top: 114, placement: 'below' })
  assert.equal(positionSelectionAction({ ...rect, top: 600, bottom: 622 }, { width: 90, height: 32 }, { width: 320, height: 500 }, 76), null)
  const anchor = { ...rect, left: 700, right: 760, top: 400, bottom: 422 }
  const reading = { left: 350, right: 1170, top: 100, bottom: 900, width: 820, height: 800 }
  const card = positionVocabularyCard(anchor, reading, { width: 360, height: 420 }, { width: 1600, height: 900 }, 76)
  assert.deepEqual(card, { left: 1194, top: 376, placement: 'right', maxHeight: 792, width: 360 })
  assert.ok(card!.left >= reading.right + wideReaderLayout.vocabularyGap)

  const leftReading = { ...reading, left: 430, right: 1250 }
  const leftCard = positionVocabularyCard(anchor, leftReading, { width: 360, height: 420 }, { width: 1600, height: 900 }, 76)
  assert.deepEqual(leftCard, { left: 46, top: 376, placement: 'left', maxHeight: 792, width: 360 })
  assert.ok(leftCard!.left + 360 <= leftReading.left - wideReaderLayout.vocabularyGap)

  const reservedReader = { ...reading, left: 78, right: 818, width: 740 }
  const reservedCard = positionVocabularyCard(anchor, reservedReader, { width: 360, height: 420 }, { width: 1280, height: 900 }, 76)
  assert.deepEqual(reservedCard, { left: 842, top: 376, placement: 'right', maxHeight: 792, width: 360 })

  const laptopReading = { ...reading, left: 272.5, right: 1092.5 }
  const laptopCard = positionVocabularyCard(anchor, laptopReading, { width: 360, height: 420 }, { width: 1365, height: 900 }, 76)
  assert.deepEqual(laptopCard, { left: 545, top: 434, placement: 'below', maxHeight: 450, width: 360 })
  assert.ok(laptopCard!.top > anchor.bottom)

  const lowAnchor = { ...anchor, top: 700, bottom: 722 }
  const aboveCard = positionVocabularyCard(lowAnchor, laptopReading, { width: 360, height: 420 }, { width: 1365, height: 900 }, 76)
  assert.deepEqual(aboveCard, { left: 545, top: 268, placement: 'above', maxHeight: 596, width: 360 })
  assert.ok(aboveCard!.top + 420 < lowAnchor.top)
  assert.equal(isRectVisible({ top: 900, bottom: 930 }, { width: 1365, height: 900 }, 76), false)
})

test('late and out-of-order responses cannot replace the latest panel request', () => {
  const gate = createVocabularyRequestGate()
  const first = gate.begin()
  const second = gate.begin()
  assert.equal(gate.isCurrent(first), false)
  assert.equal(gate.isCurrent(second), true)
  gate.invalidate()
  assert.equal(gate.isCurrent(second), false)
})

test('reader captures paragraph anchors and only blocks progress for overlay vocabulary modes', () => {
  assert.match(reader, /selectionAnchor\(browserSelection\.getRangeAt\(0\), articleRef\.current\)/)
  assert.match(reader, /data-paragraph-id=\{paragraph\.id\}/)
  assert.match(reader, /window\.getSelection\(\)\?\.removeAllRanges\(\)/)
  assert.match(reader, /document\.addEventListener\('pointerdown', onPointerDown, true\)/)
  assert.match(reader, /onPointerDown=\{event => event\.preventDefault\(\)\}/)
  assert.match(reader, /activeSelection\.expandedFrom \? `Explain/)
  assert.match(reader, /vocabularyBlocksProgress\.current \|\| conflictPosition\.current/)
  assert.match(reader, /pendingLayoutAnchor\.current = captureCurrentReadingAnchor\(\)/)
  assert.match(reader, /vocabulary-side-open/)
  assert.match(reader, /vocabularyModeRef\.current !== 'side'/)
  assert.match(reader, /onPreviewSource=\{openPreview\}/)
  assert.match(reader, /showReadingPlaceCue\(closedOccurrence\)/)
  assert.match(reader, /focus\(\{ preventScroll: true \}\)/)
  assert.match(reader, /readingPlaceCueParts\(paragraph\.text, paragraph\.id, readingPlaceCue\)/)
  assert.match(reader, /clearReadingPlaceCue\(\)[\s\S]*selectionRef\.current = result\.anchor/)
  assert.match(reader, /clearReadingPlaceCue\(\)[\s\S]*setData\(null\)/)
  const closeHandler = reader.slice(reader.indexOf('const closeVocabulary ='), reader.indexOf('const retryGeneration ='))
  assert.match(closeHandler, /showReadingPlaceCue\(closedOccurrence\)/)
  assert.doesNotMatch(closeHandler, /explainVocabulary|runVocabularyRequest/)
})

test('touch selection uses one measured reserved-space bar and keeps desktop floating behavior', () => {
  assert.match(reader, /window\.matchMedia\('\(any-pointer: coarse\)'\)/)
  assert.match(reader, /selectionActionMode === 'floating'/)
  assert.match(reader, /selectionActionMode === 'bar'/)
  assert.match(reader, /className="mobile-selection-bar" role="toolbar" aria-label="Selected text actions"/)
  assert.match(reader, /Selected text: <\/span>\{activeSelection\.selectedText\}/)
  assert.match(reader, /className="mobile-selection-explain"[^>]*onPointerDown=\{event => event\.preventDefault\(\)\}[^>]*onClick=\{\(\) => explainSelection\(activeSelection\)\}/)
  assert.match(reader, /className="mobile-selection-dismiss" aria-label="Dismiss selection"/)
  assert.match(reader, /new ResizeObserver\(updateHeight\)/)
  assert.match(reader, /setSelection\(undefined\); setSelectionActionPosition\(undefined\); setSelectionMessage\(''\)/)
  assert.match(reader, /requestAnimationFrame\(\(\) => requestAnimationFrame\(\(\) => restoreLayoutAnchor\(anchor\)\)\)/)
  assert.match(reader, /window\.getSelection\(\)\?\.removeAllRanges\(\)/)
  assert.doesNotMatch(reader, /const prepareActionUpdate = \(\) => \{[^}]*setSelection\(undefined\)/s)

  assert.match(css, /\.reader-screen\.selection-bar-open\s*\{[^}]*padding-bottom:\s*var\(--selection-bar-space[^}]*scroll-padding-bottom:/s)
  assert.match(css, /\.mobile-selection-bar\s*\{[^}]*position:\s*fixed[^}]*grid-template-columns:\s*minmax\(0, 1fr\) auto 44px[^}]*env\(safe-area-inset-bottom\)/s)
  assert.match(css, /\.mobile-selection-explain, \.mobile-selection-dismiss\s*\{[^}]*min-width:\s*44px[^}]*min-height:\s*44px/s)
  assert.match(css, /\.reader-screen\.selection-bar-open \.save-state\s*\{[^}]*var\(--selection-bar-space/s)
  assert.match(css, /\.reading-place-cue\s*\{[^}]*animation:\s*reading-place-cue 1\.8s ease-out forwards/s)
  assert.match(css, /\.paragraph-wrap p\[tabindex="-1"\]:focus\s*\{[^}]*outline:\s*none/s)
  assert.match(css, /@keyframes reading-place-cue[\s\S]*var\(--reader-cue\)/)
  assert.match(css, /@media \(prefers-reduced-motion: reduce\)[^{]*\{[\s\S]*\.reading-place-cue\s*\{[^}]*animation:\s*none/s)
  assert.match(css, /\.theme-dark\s*\{[^}]*--reader-cue:/s)
})

test('panel has separate non-modal card and modal sheet accessibility', () => {
  assert.match(panel, /aria-modal=\{presentation === 'sheet' \? 'true' : 'false'\}/)
  assert.match(panel, /aria-live="polite"/)
  assert.match(panel, /event\.key === 'Escape'/)
  assert.match(panel, /presentation !== 'sheet'/)
  assert.match(panel, /presentation === 'card'/)
  assert.match(panel, /nextPresentation === 'card' && !isRectVisible/)
  assert.match(panel, /Retry saving/)
  assert.match(panel, /PDF p\. \{sourcePage\}/)
  assert.match(panel, /Saved to vocabulary/)
  assert.match(panel, /AI explanations aren’t configured/)
  assert.match(panel, /errorCode !== 'ai_not_configured'/)
  assert.match(panel, /<summary>In your book<\/summary>/)
  assert.match(panel, /open=\{sourceExpanded\}/)
  assert.match(panel, /rangeFromTextOffsets/)
  assert.doesNotMatch(panel, /selection\.rect/)
})

test('API and notes UI list, regroup, preview, and remove only persisted notes', () => {
  assert.match(api, /vocabulary-explanations\/retry-save/)
  assert.match(api, /getVocabularyNotes/)
  assert.match(api, /deleteVocabularyNote/)
  assert.match(notes, /note\.sectionId \?\? `\$\{note\.sectionOrder\}:\$\{note\.sectionTitle\}`/)
  assert.match(notes, /setPreviewPage\(note\.sourcePage\)/)
  assert.match(notes, /Remove note/)
})

test('card and sheet have bounded scrolling and phone safe-area controls', () => {
  assert.match(css, /\.vocabulary-panel-body[^}]*overflow-y: auto/)
  assert.match(css, /\.vocabulary-sheet[^}]*max-height: min\(68dvh/)
  assert.match(css, /\.vocabulary-panel-meta[^}]*env\(safe-area-inset-bottom\)/)
  assert.match(css, /\.vocabulary-card \.vocabulary-panel:not/)
})

test('card wheel input stays in the panel and cannot chain into reader scrolling', () => {
  assert.deepEqual(cardWheelDecision({ deltaY: 120, scrollTop: 40, scrollHeight: 500, clientHeight: 200, targetInsideBody: true }),
    { consume: true, preventDefault: false })
  assert.deepEqual(cardWheelDecision({ deltaY: 120, scrollTop: 300, scrollHeight: 500, clientHeight: 200, targetInsideBody: true }),
    { consume: true, preventDefault: true })
  assert.deepEqual(cardWheelDecision({ deltaY: -80, scrollTop: 0, scrollHeight: 500, clientHeight: 200, targetInsideBody: true }),
    { consume: true, preventDefault: true })
  assert.deepEqual(cardWheelDecision({ deltaY: 90, scrollTop: 25, scrollHeight: 500, clientHeight: 200, targetInsideBody: false }),
    { consume: true, preventDefault: true, nextScrollTop: 115 })
  assert.deepEqual(cardWheelDecision({ deltaY: 90, scrollTop: 0, scrollHeight: 180, clientHeight: 200, targetInsideBody: false }),
    { consume: true, preventDefault: true, nextScrollTop: 0 })
})
