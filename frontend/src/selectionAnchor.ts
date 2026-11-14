import type { TextSelectionAnchor } from './types'

export type SelectionResult = { anchor?: TextSelectionAnchor; error?: string }

export interface NormalizedSelection {
  startOffset: number
  endOffset: number
  selectedText: string
  expandedFrom?: string
}

const wordPattern = /[\p{L}\p{N}\p{M}]+(?:['’\-‐‑‒–—][\p{L}\p{N}\p{M}]+)*/gu

export function normalizeSelectionOffsets(fullText: string, rawStart: number, rawEnd: number): NormalizedSelection | { error: string } {
  let start = Math.min(rawStart, rawEnd)
  let end = Math.max(rawStart, rawEnd)
  while (start < end && /\s/u.test(fullText[start])) start++
  while (end > start && /\s/u.test(fullText[end - 1])) end--
  if (start >= end) return { error: 'Select a word or short phrase containing letters or numbers.' }

  const original = fullText.slice(start, end)
  const tokens = [...fullText.matchAll(wordPattern)]
  const overlapping = tokens.filter(match => {
    const tokenStart = match.index
    const tokenEnd = tokenStart + match[0].length
    return tokenEnd > start && tokenStart < end
  })
  if (overlapping.length === 0) return { error: 'Select a word or short phrase containing letters or numbers.' }

  const first = overlapping[0]
  const last = overlapping.at(-1)!
  const firstStart = first.index
  const lastEnd = last.index + last[0].length
  const startsInsideWord = start > firstStart && start < firstStart + first[0].length
  const endsInsideWord = end > last.index && end < lastEnd
  if (startsInsideWord) start = firstStart
  if (endsInsideWord) end = lastEnd

  const selectedText = fullText.slice(start, end)
  const validationError = validateSelectionText(selectedText)
  if (validationError) return { error: validationError }
  return { startOffset: start, endOffset: end, selectedText,
    expandedFrom: selectedText === original ? undefined : original }
}

export function selectionAnchor(range: Range, reader: HTMLElement): SelectionResult {
  if (range.collapsed) return {}
  const startParagraph = paragraphElement(range.startContainer)
  const endParagraph = paragraphElement(range.endContainer)
  const intersectsReader = reader.contains(range.commonAncestorContainer)
    || Boolean(startParagraph && reader.contains(startParagraph)) || Boolean(endParagraph && reader.contains(endParagraph))
  if (!intersectsReader) return {}
  if (!startParagraph || !endParagraph || !reader.contains(startParagraph) || !reader.contains(endParagraph))
    return { error: 'Select text from the extracted book, not its controls.' }
  if (startParagraph !== endParagraph)
    return { error: 'Select a word or short phrase within one paragraph.' }

  const paragraphId = startParagraph.dataset.paragraphId
  const pageNumber = Number(startParagraph.dataset.pageNumber)
  if (!paragraphId || !Number.isInteger(pageNumber)) return { error: 'This selection could not be linked to its source.' }

  const start = offsetWithin(startParagraph, range.startContainer, range.startOffset)
  const end = offsetWithin(startParagraph, range.endContainer, range.endOffset)
  const fullText = startParagraph.textContent ?? ''
  const normalized = normalizeSelectionOffsets(fullText, start, end)
  if ('error' in normalized) return { error: normalized.error }

  const rect = range.getBoundingClientRect()
  return { anchor: { paragraphId, ...normalized, pageNumber,
    rect: { left: rect.left, right: rect.right, top: rect.top, bottom: rect.bottom, width: rect.width, height: rect.height } } }
}

export function rangeFromTextOffsets(paragraph: HTMLElement, startOffset: number, endOffset: number) {
  if (startOffset < 0 || endOffset <= startOffset || endOffset > (paragraph.textContent?.length ?? 0)) return null
  const walker = document.createTreeWalker(paragraph, NodeFilter.SHOW_TEXT)
  let consumed = 0
  let start: { node: Text; offset: number } | undefined
  let end: { node: Text; offset: number } | undefined
  let node: Node | null
  while ((node = walker.nextNode())) {
    const text = node as Text
    const next = consumed + text.data.length
    if (!start && startOffset >= consumed && startOffset <= next)
      start = { node: text, offset: startOffset - consumed }
    if (endOffset >= consumed && endOffset <= next) {
      end = { node: text, offset: endOffset - consumed }
      break
    }
    consumed = next
  }
  if (!start || !end) return null
  const range = document.createRange()
  range.setStart(start.node, start.offset)
  range.setEnd(end.node, end.offset)
  return range
}

export function validateSelectionText(selectedText: string) {
  if (!selectedText || !/[\p{L}\p{N}]/u.test(selectedText)) return 'Select a word or short phrase containing letters or numbers.'
  if ([...selectedText].length > 160) return 'Select no more than 160 characters.'
  const words = selectedText.match(wordPattern) ?? []
  return words.length > 12 ? 'Select no more than 12 words.' : undefined
}

function paragraphElement(node: Node) {
  const element = node.nodeType === Node.ELEMENT_NODE ? node as Element : node.parentElement
  return element?.closest<HTMLParagraphElement>('p[data-paragraph-id]') ?? null
}

function offsetWithin(paragraph: HTMLElement, container: Node, offset: number) {
  const prefix = document.createRange()
  prefix.selectNodeContents(paragraph)
  prefix.setEnd(container, offset)
  return prefix.toString().length
}
