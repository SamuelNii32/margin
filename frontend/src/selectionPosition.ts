import type { TextSelectionAnchor } from './types'

export interface ViewportBox { width: number; height: number; offsetLeft?: number; offsetTop?: number }
export interface ElementSize { width: number; height: number }
export interface RectBox { left: number; right: number; top: number; bottom: number; width: number; height: number }
export const vocabularySheetBreakpoint = 600
export const wideReaderLayout = {
  textWidth: 656,
  sourceGap: 20,
  sourceWidth: 64,
  vocabularyGap: 24,
  vocabularyWidth: 360,
  outerPadding: 32,
} as const
export const wideReaderLayoutWidth = wideReaderLayout.textWidth + wideReaderLayout.sourceGap
  + wideReaderLayout.sourceWidth + wideReaderLayout.vocabularyGap + wideReaderLayout.vocabularyWidth
export const wideReaderLayoutBreakpoint = wideReaderLayoutWidth + wideReaderLayout.outerPadding * 2

export function selectionActionPresentation(viewportWidth: number, coarsePointer = false) {
  return viewportWidth <= 760 || coarsePointer ? 'bar' as const : 'floating' as const
}

export function vocabularyPresentation(viewportWidth: number) {
  if (viewportWidth < vocabularySheetBreakpoint) return 'sheet' as const
  return viewportWidth >= wideReaderLayoutBreakpoint ? 'side' as const : 'card' as const
}

export function positionSelectionAction(rect: TextSelectionAnchor['rect'], size: ElementSize, viewport: ViewportBox, toolbarBottom = 0) {
  const gap = 10
  const margin = 10
  const viewportLeft = viewport.offsetLeft ?? 0
  const viewportTop = viewport.offsetTop ?? 0
  const viewportRight = viewportLeft + viewport.width
  const viewportBottom = viewportTop + viewport.height
  const minimumTop = Math.max(viewportTop + margin, toolbarBottom + margin)
  if (rect.bottom <= minimumTop || rect.top >= viewportBottom - margin) return null
  const above = rect.top - size.height - gap
  const below = rect.bottom + gap
  const top = above >= minimumTop
    ? above
    : Math.min(Math.max(below, minimumTop), viewportBottom - size.height - margin)
  const centered = rect.left + rect.width / 2 - size.width / 2
  const left = Math.min(Math.max(centered, viewportLeft + margin), viewportRight - size.width - margin)
  return { left, top, placement: above >= minimumTop ? 'above' as const : 'below' as const }
}

export function isRectVisible(rect: Pick<RectBox, 'top' | 'bottom'>, viewport: ViewportBox, toolbarBottom = 0) {
  const viewportTop = viewport.offsetTop ?? 0
  const viewportBottom = viewportTop + viewport.height
  return rect.bottom > Math.max(viewportTop, toolbarBottom) && rect.top < viewportBottom
}

export function positionVocabularyCard(rect: TextSelectionAnchor['rect'], readingColumn: RectBox, size: ElementSize, viewport: ViewportBox, toolbarBottom = 0) {
  const clearance = wideReaderLayout.vocabularyGap
  const selectionClearance = 12
  const margin = 16
  const viewportLeft = viewport.offsetLeft ?? 0
  const viewportTop = viewport.offsetTop ?? 0
  const viewportRight = viewportLeft + viewport.width
  const viewportBottom = viewportTop + viewport.height
  const minimumTop = Math.max(viewportTop + margin, toolbarBottom + margin)
  const availableViewportHeight = Math.max(0, viewportBottom - margin - minimumTop)
  const width = Math.min(360, Math.max(0, viewport.width - margin * 2))
  const rightPosition = readingColumn.right + clearance
  const leftPosition = readingColumn.left - clearance - width
  const availableRight = viewportRight - margin - rightPosition
  const availableLeft = leftPosition - (viewportLeft + margin)
  let left: number
  let placement: 'right' | 'left' | 'above' | 'below'
  if (availableRight >= width) { left = rightPosition; placement = 'right' }
  else if (availableLeft >= 0) { left = leftPosition; placement = 'left' }
  else {
    const availableAbove = Math.max(0, rect.top - selectionClearance - minimumTop)
    const belowTop = rect.bottom + selectionClearance
    const availableBelow = Math.max(0, viewportBottom - margin - belowTop)
    const useBelow = availableBelow >= availableAbove
    const availableHeight = useBelow ? availableBelow : availableAbove
    const renderedHeight = Math.min(size.height, availableHeight)
    const centered = rect.left + rect.width / 2 - width / 2
    left = Math.min(Math.max(centered, viewportLeft + margin), viewportRight - margin - width)
    placement = useBelow ? 'below' : 'above'

    return {
      left,
      top: useBelow ? belowTop : rect.top - selectionClearance - renderedHeight,
      placement,
      maxHeight: availableHeight,
      width,
    }
  }
  const nearbyTop = rect.top - 24
  const renderedHeight = Math.min(size.height, availableViewportHeight)
  const top = Math.min(Math.max(nearbyTop, minimumTop), viewportBottom - renderedHeight - margin)
  return { left, top, placement, maxHeight: availableViewportHeight, width }
}
