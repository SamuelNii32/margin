import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { rangeFromTextOffsets } from '../selectionAnchor'
import { isRectVisible, positionVocabularyCard, vocabularyPresentation } from '../selectionPosition'
import { cardWheelDecision } from '../panelScroll'
import type { TextSelectionAnchor, VocabularyLookup } from '../types'

interface Props {
  selection: TextSelectionAnchor
  lookup?: VocabularyLookup
  loading: boolean
  requestError?: string
  requestErrorCode?: string
  errorSource?: { sentence?: string; page?: number }
  onClose: () => void
  onRetryGeneration: () => void
  onCheckStatus: () => void
  onRetrySave: () => void
  onPreviewSource: (page: number) => void
}

type Presentation = 'card' | 'sheet' | 'side'
type CardPosition = {
  left: number
  top: number
  placement: 'right' | 'left' | 'above' | 'below'
  maxHeight: number
  width: number
}

export function VocabularyPanel({ selection, lookup, loading, requestError, requestErrorCode, errorSource,
  onClose, onRetryGeneration, onCheckStatus, onRetrySave, onPreviewSource }: Props) {
  const closeButton = useRef<HTMLButtonElement>(null)
  const panel = useRef<HTMLElement>(null)
  const returnFocus = useRef<HTMLElement | null>(null)
  const closeAction = useRef(onClose)
  const placementFrame = useRef<number | undefined>(undefined)
  const [presentation, setPresentation] = useState<Presentation>(() => vocabularyPresentation(window.innerWidth))
  const [cardPosition, setCardPosition] = useState<CardPosition>()
  const [expanded, setExpanded] = useState(false)
  const [sourceExpanded, setSourceExpanded] = useState(false)
  closeAction.current = onClose

  const place = useCallback(() => {
    window.cancelAnimationFrame(placementFrame.current ?? 0)
    const nextPresentation = vocabularyPresentation(window.innerWidth)
    if (nextPresentation === 'sheet') { setPresentation('sheet'); setCardPosition(undefined); return }
    setPresentation(nextPresentation)
    placementFrame.current = requestAnimationFrame(() => {
      if (!panel.current) return
      const visual = window.visualViewport
      const toolbarBottom = document.querySelector('.reader-header')?.getBoundingClientRect().bottom ?? 0
      const readingColumn = document.querySelector('.reading-column')?.getBoundingClientRect()
      const paragraph = document.querySelector<HTMLElement>(`p[data-paragraph-id="${selection.paragraphId}"]`)
      const range = paragraph ? rangeFromTextOffsets(paragraph, selection.startOffset, selection.endOffset) : null
      if (!range || range.toString() !== selection.selectedText) { closeAction.current(); return }
      const anchor = range.getBoundingClientRect()
      const viewport = {
        width: Math.min(visual?.width ?? window.innerWidth, window.innerWidth),
        height: Math.min(visual?.height ?? window.innerHeight, window.innerHeight),
        offsetLeft: visual?.offsetLeft ?? 0,
        offsetTop: visual?.offsetTop ?? 0,
      }
      if (nextPresentation === 'card' && !isRectVisible(anchor, viewport, toolbarBottom)) { closeAction.current(); return }
      if (!readingColumn) { closeAction.current(); return }
      const size = { width: Math.min(360, viewport.width - 32), height: naturalPanelHeight(panel.current) }
      const position = positionVocabularyCard(anchor, readingColumn, size, viewport, toolbarBottom)
      setCardPosition(previous => samePosition(previous, position) ? previous : position)
    })
  }, [selection.endOffset, selection.paragraphId, selection.selectedText, selection.startOffset])

  useLayoutEffect(place, [place, loading, lookup, requestError, errorSource, expanded, sourceExpanded, presentation])
  useEffect(() => {
    window.addEventListener('resize', place)
    window.addEventListener('scroll', place, { passive: true })
    window.visualViewport?.addEventListener('resize', place)
    window.visualViewport?.addEventListener('scroll', place)
    const observer = new ResizeObserver(place)
    const readingColumn = document.querySelector('.reading-column')
    const paragraph = document.querySelector(`p[data-paragraph-id="${selection.paragraphId}"]`)
    if (readingColumn) observer.observe(readingColumn)
    if (paragraph) observer.observe(paragraph)
    if (panel.current) {
      observer.observe(panel.current.querySelector('.vocabulary-panel-header') ?? panel.current)
      observer.observe(panel.current.querySelector('.vocabulary-panel-body') ?? panel.current)
      observer.observe(panel.current.querySelector('.vocabulary-panel-meta') ?? panel.current)
    }
    const onFontsChanged = () => place()
    document.fonts?.addEventListener('loadingdone', onFontsChanged)
    return () => {
      window.cancelAnimationFrame(placementFrame.current ?? 0)
      window.removeEventListener('resize', place)
      window.removeEventListener('scroll', place)
      window.visualViewport?.removeEventListener('resize', place)
      window.visualViewport?.removeEventListener('scroll', place)
      document.fonts?.removeEventListener('loadingdone', onFontsChanged)
      observer.disconnect()
    }
  }, [place, presentation, selection.paragraphId])

  useEffect(() => {
    const element = panel.current
    const body = element?.querySelector<HTMLElement>('.vocabulary-panel-body')
    if (presentation === 'sheet' || !element || !body) return

    const containCardWheel = (event: WheelEvent) => {
      // Ctrl+wheel is browser/page zoom. Let it run; resize/visualViewport listeners
      // will rebuild the source range and position the card afterward.
      if (event.ctrlKey) return
      const decision = cardWheelDecision({
        deltaY: event.deltaY,
        scrollTop: body.scrollTop,
        scrollHeight: body.scrollHeight,
        clientHeight: body.clientHeight,
        targetInsideBody: event.target instanceof Node && body.contains(event.target),
      })
      if (!decision.consume) return
      event.stopPropagation()
      if (decision.preventDefault) event.preventDefault()
      if (decision.nextScrollTop !== undefined) body.scrollTop = decision.nextScrollTop
    }

    element.addEventListener('wheel', containCardWheel, { passive: false })
    return () => element.removeEventListener('wheel', containCardWheel)
  }, [presentation])

  useEffect(() => {
    if (!returnFocus.current) returnFocus.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') { closeAction.current(); return }
      if (presentation !== 'sheet' || event.key !== 'Tab' || !panel.current) return
      const focusable = [...panel.current.querySelectorAll<HTMLElement>('button:not(:disabled), [href], summary, [tabindex]:not([tabindex="-1"])')]
      if (focusable.length === 0) return
      const first = focusable[0]; const last = focusable.at(-1)!
      if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus() }
      else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus() }
    }
    const onOutsidePointer = (event: PointerEvent) => {
      const target = event.target as Element | null
      if (target?.closest('.pdf-modal')) return
      if (presentation === 'card' && panel.current && !panel.current.contains(target)) closeAction.current()
    }
    window.addEventListener('keydown', onKey)
    document.addEventListener('pointerdown', onOutsidePointer, true)
    if (presentation === 'sheet') {
      const scrollY = window.scrollY
      const previous = { overflow: document.body.style.overflow, position: document.body.style.position, top: document.body.style.top, width: document.body.style.width }
      Object.assign(document.body.style, { overflow: 'hidden', position: 'fixed', top: `-${scrollY}px`, width: '100%' })
      closeButton.current?.focus({ preventScroll: true })
      return () => {
        Object.assign(document.body.style, previous)
        window.scrollTo(0, scrollY)
        window.removeEventListener('keydown', onKey)
        document.removeEventListener('pointerdown', onOutsidePointer, true)
      }
    }
    return () => {
      window.removeEventListener('keydown', onKey)
      document.removeEventListener('pointerdown', onOutsidePointer, true)
    }
  }, [presentation])

  useEffect(() => () => returnFocus.current?.focus({ preventScroll: true }), [])

  const explanation = lookup?.note ?? lookup?.explanation
  const sourceSentence = lookup?.originalSentence || errorSource?.sentence
  const sourcePage = lookup?.note?.sourcePage ?? lookup?.explanation?.sourcePage ?? errorSource?.page ?? selection.pageNumber
  const errorCode = lookup?.errorCode ?? requestErrorCode
  const failed = Boolean(requestError || lookup?.state === 'failed')
  const retryable = failed && errorCode !== 'insufficient_context' && errorCode !== 'ai_not_configured' && errorCode !== 'invalid_selection'
  const style = presentation !== 'sheet' && cardPosition
    ? { left: cardPosition.left, top: cardPosition.top, maxHeight: cardPosition.maxHeight, width: cardPosition.width }
    : undefined

  return <div className={`vocabulary-panel-layer vocabulary-${presentation}${expanded ? ' vocabulary-expanded' : ''}`}>
    {presentation === 'sheet' && <div className="vocabulary-panel-backdrop" aria-hidden="true" onPointerDown={onClose} />}
    <aside ref={panel} style={style} data-placement={cardPosition?.placement} className="vocabulary-panel" role="dialog" aria-modal={presentation === 'sheet' ? 'true' : 'false'} aria-labelledby="vocabulary-panel-title">
      {presentation === 'sheet' && <span className="sheet-handle" aria-hidden="true" />}
      <header className="vocabulary-panel-header">
        <h2 id="vocabulary-panel-title">{selection.selectedText}</h2>
        <div className="panel-header-actions">
          {presentation === 'sheet' && <button className="panel-expand" onClick={() => setExpanded(value => !value)} aria-expanded={expanded}>{expanded ? 'Show less' : 'Expand'}</button>}
          <button ref={closeButton} className="panel-close" onClick={onClose} aria-label="Close explanation"><span aria-hidden="true">×</span></button>
        </div>
      </header>

      <div className="vocabulary-panel-body">
        {selection.expandedFrom && <p className="selection-expanded-note">Expanded “{selection.expandedFrom}” to the complete word.</p>}

        {explanation && <div className="explanation-sections">
          <section className="context-meaning"><h3>In this context</h3><p>{explanation.contextualMeaning}</p></section>
          <section className="plain-explanation"><p>{explanation.plainEnglishExplanation}</p></section>
          <section className="example-section"><h3>Examples</h3><ol>{explanation.examples.map((example, index) => <li key={`${index}-${example}`}>{example}</li>)}</ol></section>
        </div>}

        <div className="vocabulary-status" aria-live="polite" aria-busy={loading}>
          {loading && <><span className="panel-spinner" /><span><strong>Explaining in context…</strong><small>The stored passage is being checked first.</small></span></>}
          {!loading && lookup?.state === 'pending' && <><span><strong>This lookup is still being generated.</strong><small>Checking will not start another generation.</small></span><button className="text-button" onClick={onCheckStatus}>Check status</button></>}
          {!loading && lookup?.state === 'couldntSave' && <><span><strong>Couldn’t save</strong><small>{lookup.error}</small></span><button className="text-button" onClick={onRetrySave}>Retry saving</button></>}
          {!loading && failed && <><span><strong>{errorCode === 'ai_not_configured' ? 'AI explanations aren’t configured yet.' : 'Couldn’t explain this selection'}</strong>{errorCode !== 'ai_not_configured' && <small>{requestError || lookup?.error}</small>}</span>{retryable && <button className="text-button" onClick={onRetryGeneration}>Try again</button>}</>}
        </div>

        <details className="source-excerpt" open={sourceExpanded} onToggle={event => setSourceExpanded(event.currentTarget.open)}>
          <summary>In your book</summary>
          {sourceSentence ? <blockquote>{sourceSentence}</blockquote> : <p>Source context will appear here after the stored selection is validated.</p>}
        </details>
      </div>

      <footer className="vocabulary-panel-meta">
        <span className={`save-indicator ${lookup?.state === 'saved' ? 'is-saved' : ''}`}>
          {lookup?.state === 'saved' ? <><span aria-hidden="true">✓</span> Saved to vocabulary</> : loading ? 'Not saved yet' : lookup?.state === 'couldntSave' ? 'Save incomplete' : 'Not saved'}
        </span>
        <button className="source-page" onClick={() => onPreviewSource(sourcePage)}>PDF p. {sourcePage}</button>
      </footer>
    </aside>
  </div>
}

function naturalPanelHeight(element: HTMLElement) {
  const handle = element.querySelector<HTMLElement>('.sheet-handle')
  const header = element.querySelector<HTMLElement>('.vocabulary-panel-header')
  const body = element.querySelector<HTMLElement>('.vocabulary-panel-body')
  const footer = element.querySelector<HTMLElement>('.vocabulary-panel-meta')
  return Math.ceil((handle?.offsetHeight ?? 0) + (header?.offsetHeight ?? 0)
    + (body?.scrollHeight ?? 0) + (footer?.offsetHeight ?? 0) + 2)
}

function samePosition(previous: CardPosition | undefined, next: CardPosition) {
  if (!previous || previous.placement !== next.placement) return false
  return Math.abs(previous.left - next.left) < .5 && Math.abs(previous.top - next.top) < .5
    && Math.abs(previous.maxHeight - next.maxHeight) < .5 && Math.abs(previous.width - next.width) < .5
}
