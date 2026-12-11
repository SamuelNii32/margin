import type { ChapterReviewWritingCorrection } from './types'

export type CorrectionCategory = 'spelling' | 'grammar'
export type CategorizedCorrection = ChapterReviewWritingCorrection & { category: CorrectionCategory; key: string }
export type CorrectionSegment = { text: string; correction?: CategorizedCorrection }

export function arrangeWritingCorrections(text: string, spelling: ChapterReviewWritingCorrection[], grammar: ChapterReviewWritingCorrection[]) {
  const corrections: CategorizedCorrection[] = [
    ...spelling.map((item, index) => ({ ...item, category: 'spelling' as const, key: `spelling-${index}` })),
    ...grammar.map((item, index) => ({ ...item, category: 'grammar' as const, key: `grammar-${index}` })),
  ]
  const candidates = corrections.filter(item => Number.isInteger(item.startOffset) && Number.isInteger(item.endOffset)
    && item.startOffset! >= 0 && item.endOffset! > item.startOffset! && item.endOffset! <= text.length
    && text.slice(item.startOffset!, item.endOffset!) === item.original)
  const overlapping = new Set(candidates.filter((item, index) => candidates.some((other, otherIndex) => index !== otherIndex
    && item.startOffset! < other.endOffset! && other.startOffset! < item.endOffset!)).map(item => item.key))
  const anchored = candidates.filter(item => !overlapping.has(item.key)).sort((a, b) => a.startOffset! - b.startOffset!)
  const anchoredKeys = new Set(anchored.map(item => item.key))
  const segments: CorrectionSegment[] = []
  let offset = 0
  for (const correction of anchored) {
    if (correction.startOffset! > offset) segments.push({ text: text.slice(offset, correction.startOffset!) })
    segments.push({ text: correction.original, correction })
    offset = correction.endOffset!
  }
  if (offset < text.length || text.length === 0) segments.push({ text: text.slice(offset) })
  return { segments, unanchored: corrections.filter(item => !anchoredKeys.has(item.key)) }
}
