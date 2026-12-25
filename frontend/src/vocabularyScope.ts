import type { BookDetail, Chapter, VocabularyNote } from './types'

export type VocabularyScopeMode = 'all' | 'section' | 'range'
export interface VocabularyScopeSelection {
  mode: VocabularyScopeMode
  sectionId: string
  startSectionId: string
  endSectionId: string
}

export const allVocabularyScope = (): VocabularyScopeSelection => ({ mode: 'all', sectionId: '', startSectionId: '', endSectionId: '' })

export function orderedVocabularySections(book: BookDetail): Chapter[] {
  return [...book.chapters].sort((left, right) => left.order - right.order || left.startReadingOrder - right.startReadingOrder)
}

export function sectionTypeLabel(kind: Chapter['kind']): string {
  return kind === 'frontMatter' ? 'Front matter' : kind === 'backMatter' ? 'Back matter' : kind === 'part' ? 'Part' : 'Chapter'
}

export function sectionOptionLabel(section: Chapter): string {
  return `${sectionTypeLabel(section.kind)} — ${section.title}`
}

export function vocabularyScopeError(book: BookDetail, selection: VocabularyScopeSelection): string | undefined {
  if (selection.mode === 'all') return undefined
  const sections = orderedVocabularySections(book)
  if (selection.mode === 'section')
    return sections.some(section => section.id === selection.sectionId) ? undefined : 'Choose a saved reading section.'
  const start = sections.find(section => section.id === selection.startSectionId)
  const end = sections.find(section => section.id === selection.endSectionId)
  if (!start || !end) return 'Choose both a From and Through section.'
  if (start.order > end.order || start.startReadingOrder > end.endReadingOrder)
    return 'The From section must come before or match the Through section.'
  return undefined
}

export function vocabularyScopeBounds(book: BookDetail, selection: VocabularyScopeSelection): { start: number; end: number } | undefined {
  if (selection.mode === 'all') return undefined
  const sections = orderedVocabularySections(book)
  const start = sections.find(section => section.id === (selection.mode === 'section' ? selection.sectionId : selection.startSectionId))
  const end = sections.find(section => section.id === (selection.mode === 'section' ? selection.sectionId : selection.endSectionId))
  return start && end ? { start: start.startReadingOrder, end: end.endReadingOrder } : undefined
}

export function notesInVocabularyScope(notes: VocabularyNote[], book: BookDetail, selection: VocabularyScopeSelection): VocabularyNote[] {
  const bounds = vocabularyScopeBounds(book, selection)
  if (selection.mode !== 'all' && !bounds) return []
  return bounds ? notes.filter(note => note.readingOrder >= bounds.start && note.readingOrder <= bounds.end) : notes
}

export function vocabularyScopeRequest(selection: VocabularyScopeSelection): { sectionId?: string; startSectionId?: string; endSectionId?: string } {
  if (selection.mode === 'section') return { sectionId: selection.sectionId }
  if (selection.mode === 'range') return { startSectionId: selection.startSectionId, endSectionId: selection.endSectionId }
  return {}
}

export function eligibleVocabularySenseCount(notes: VocabularyNote[]): number {
  return new Set(notes.map(note => `${note.selectedText.trim().toLocaleLowerCase()}\n${note.contextualMeaning.trim().toLocaleLowerCase()}`)).size
}
