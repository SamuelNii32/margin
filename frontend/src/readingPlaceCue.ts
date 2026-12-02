import type { TextSelectionAnchor } from './types'

export interface ReadingPlaceCueParts {
  before: string
  selected: string
  after: string
}

export function readingPlaceCueParts(text: string, paragraphId: string, selection?: TextSelectionAnchor): ReadingPlaceCueParts | undefined {
  if (!selection || selection.paragraphId !== paragraphId
    || selection.startOffset < 0 || selection.endOffset <= selection.startOffset || selection.endOffset > text.length) return undefined
  const selected = text.slice(selection.startOffset, selection.endOffset)
  if (selected !== selection.selectedText) return undefined
  return { before: text.slice(0, selection.startOffset), selected, after: text.slice(selection.endOffset) }
}

export const readingPlaceCueDuration = (reducedMotion: boolean) => reducedMotion ? 900 : 1800
