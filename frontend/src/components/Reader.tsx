import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { ApiError, explainVocabulary, getReader, getVocabularyLookup, retryVocabularyGeneration, retryVocabularySave } from '../api'
import { hasUnsyncedChanges, readStoredProgress, requiresChapterReview, resolveResumePosition, writeStoredProgress } from '../readingProgress'
import { readingPositionSyncFor } from '../readingPositionSync'
import { rangeFromTextOffsets, selectionAnchor } from '../selectionAnchor'
import { positionSelectionAction, selectionActionPresentation, vocabularyPresentation } from '../selectionPosition'
import { readingPlaceCueDuration, readingPlaceCueParts } from '../readingPlaceCue'
import type { BookDetail, Chapter, ReaderData, ReadingIntent, ReadingPosition, TextSelectionAnchor, VocabularyLookup } from '../types'
import { VocabularyPanel } from './VocabularyPanel'
import { createVocabularyRequestGate } from '../vocabularyRequestGate'

const PdfPreview = lazy(() => import('./PdfPreview'))

type Theme = 'light' | 'warm' | 'dark'
type SaveState = 'Saved' | 'Saving' | 'Couldn’t sync' | 'Progress conflict'
type VocabularyPresentation = ReturnType<typeof vocabularyPresentation>
type SelectionActionPresentation = ReturnType<typeof selectionActionPresentation>
type LayoutAnchor = { paragraphId: string; startOffset: number; endOffset: number; viewportTop: number }

interface ReaderProps {
  accountId: string
  book: BookDetail
  chapter: Chapter
  intent: ReadingIntent
  onBack: () => void
  onRequiredReview: (chapterId: string) => void
  onReview: () => void
  onUseServerPosition: (position: ReadingPosition) => void
  onOpenVocabulary: (position?: ReadingPosition) => void
}

export function Reader({ accountId, book, chapter, intent, onBack, onRequiredReview, onReview, onUseServerPosition, onOpenVocabulary }: ReaderProps) {
  const readingPositionSync = readingPositionSyncFor(accountId)
  const [data, setData] = useState<ReaderData | null>(null)
  const [loadError, setLoadError] = useState('')
  const [requiredReview, setRequiredReview] = useState<{ id: string; title?: string }>()
  const [fontSize, setFontSize] = useState(() => Number(localStorage.getItem('margin:font-size') ?? 20))
  const [theme, setTheme] = useState<Theme>(() => (localStorage.getItem('margin:theme') as Theme | null) ?? 'warm')
  const [saveState, setSaveState] = useState<SaveState>('Saved')
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [conflict, setConflict] = useState<ReadingPosition | undefined>()
  const [selection, setSelection] = useState<TextSelectionAnchor>()
  const [selectionActionPosition, setSelectionActionPosition] = useState<{ left: number; top: number; placement: 'above' | 'below' }>()
  const [selectionMessage, setSelectionMessage] = useState('')
  const [selectionActionMode, setSelectionActionMode] = useState<SelectionActionPresentation>(() => selectionActionPresentation(
    window.innerWidth, window.matchMedia('(any-pointer: coarse)').matches))
  const [selectionBarHeight, setSelectionBarHeight] = useState(72)
  const [panelSelection, setPanelSelection] = useState<TextSelectionAnchor>()
  const [readingPlaceCue, setReadingPlaceCue] = useState<TextSelectionAnchor>()
  const [vocabularyLookup, setVocabularyLookup] = useState<VocabularyLookup>()
  const [vocabularyLoading, setVocabularyLoading] = useState(false)
  const [vocabularyError, setVocabularyError] = useState('')
  const [vocabularyErrorCode, setVocabularyErrorCode] = useState<string>()
  const [vocabularyErrorSource, setVocabularyErrorSource] = useState<{ sentence?: string; page?: number }>()
  const [vocabularyMode, setVocabularyMode] = useState<VocabularyPresentation>(() => vocabularyPresentation(window.innerWidth))
  const articleRef = useRef<HTMLElement>(null)
  const selectionActionRef = useRef<HTMLButtonElement>(null)
  const selectionBarRef = useRef<HTMLElement>(null)
  const selectionRef = useRef<TextSelectionAnchor | undefined>(selection)
  const serverPosition = useRef<ReadingPosition | undefined>(undefined)
  const draftPosition = useRef<ReadingPosition | undefined>(undefined)
  const conflictPosition = useRef<ReadingPosition | undefined>(undefined)
  const saveInFlight = useRef(false)
  const saveTimer = useRef<number | undefined>(undefined)
  const progressSuppressed = useRef(true)
  const previewOpen = useRef(false)
  const vocabularyOpen = useRef(false)
  const vocabularyModeRef = useRef<VocabularyPresentation>(vocabularyMode)
  const vocabularyBlocksProgress = useRef(false)
  const pendingLayoutAnchor = useRef<LayoutAnchor | undefined>(undefined)
  const readingPlaceCueTimer = useRef<number | undefined>(undefined)
  const vocabularyRequest = useRef(createVocabularyRequestGate())
  vocabularyModeRef.current = vocabularyMode
  selectionRef.current = selection
  vocabularyBlocksProgress.current = Boolean(panelSelection && vocabularyMode !== 'side')

  const clearReadingPlaceCue = () => {
    window.clearTimeout(readingPlaceCueTimer.current)
    readingPlaceCueTimer.current = undefined
    setReadingPlaceCue(undefined)
  }

  const showReadingPlaceCue = (occurrence: TextSelectionAnchor) => {
    window.clearTimeout(readingPlaceCueTimer.current)
    setReadingPlaceCue(occurrence)
    requestAnimationFrame(() => {
      document.querySelector<HTMLElement>(`p[data-paragraph-id="${occurrence.paragraphId}"]`)?.focus({ preventScroll: true })
    })
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches
    readingPlaceCueTimer.current = window.setTimeout(() => {
      readingPlaceCueTimer.current = undefined
      setReadingPlaceCue(undefined)
    }, readingPlaceCueDuration(reducedMotion))
  }

  const captureLayoutAnchor = (paragraphId: string, offset: number, fallbackEnd?: number): LayoutAnchor | undefined => {
    const paragraph = document.querySelector<HTMLElement>(`p[data-paragraph-id="${paragraphId}"]`)
    const length = paragraph?.textContent?.length ?? 0
    if (!paragraph || length === 0) return undefined
    const startOffset = Math.min(Math.max(0, offset), Math.max(0, length - 1))
    const endOffset = Math.min(length, Math.max(startOffset + 1, fallbackEnd ?? startOffset + 1))
    const range = rangeFromTextOffsets(paragraph, startOffset, endOffset)
    if (!range) return undefined
    return { paragraphId, startOffset, endOffset, viewportTop: range.getBoundingClientRect().top }
  }

  const restoreLayoutAnchor = (anchor: LayoutAnchor) => {
    const paragraph = document.querySelector<HTMLElement>(`p[data-paragraph-id="${anchor.paragraphId}"]`)
    const range = paragraph ? rangeFromTextOffsets(paragraph, anchor.startOffset, anchor.endOffset) : null
    if (!range) return
    const delta = range.getBoundingClientRect().top - anchor.viewportTop
    if (Math.abs(delta) < .5) return
    const previousBehavior = document.documentElement.style.scrollBehavior
    document.documentElement.style.scrollBehavior = 'auto'
    window.scrollTo({ top: Math.max(0, window.scrollY + delta) })
    document.documentElement.style.scrollBehavior = previousBehavior
  }

  const clearSelectionAction = (clearBrowserSelection = false) => {
    const current = selectionRef.current
    const anchor = current && captureLayoutAnchor(current.paragraphId, current.startOffset, current.endOffset)
    selectionRef.current = undefined
    setSelection(undefined); setSelectionActionPosition(undefined)
    if (clearBrowserSelection) window.getSelection()?.removeAllRanges()
    if (anchor) requestAnimationFrame(() => requestAnimationFrame(() => restoreLayoutAnchor(anchor)))
  }

  const captureCurrentReadingAnchor = () => {
    if (!data) return undefined
    const candidates = data.paragraphs.map(paragraph => ({ paragraph, element: document.getElementById(`paragraph-${paragraph.id}`) })).filter(item => item.element)
    const visible = candidates.find(item => item.element!.getBoundingClientRect().bottom > 120) ?? candidates.at(-1)
    if (!visible) return undefined
    const rect = visible.element!.getBoundingClientRect()
    const ratio = Math.max(0, Math.min(1, (120 - rect.top) / Math.max(rect.height, 1)))
    return captureLayoutAnchor(visible.paragraph.id, Math.floor(visible.paragraph.text.length * ratio))
  }

  useLayoutEffect(() => {
    const anchor = pendingLayoutAnchor.current
    if (!anchor) return
    pendingLayoutAnchor.current = undefined
    let secondFrame = 0
    const firstFrame = requestAnimationFrame(() => {
      secondFrame = requestAnimationFrame(() => {
        restoreLayoutAnchor(anchor)
        window.setTimeout(() => {
          if (!previewOpen.current && !vocabularyBlocksProgress.current) progressSuppressed.current = false
        }, 180)
      })
    })
    return () => { cancelAnimationFrame(firstFrame); cancelAnimationFrame(secondFrame) }
  }, [panelSelection, vocabularyMode])

  useEffect(() => {
    const updateVocabularyMode = () => {
      const next = vocabularyPresentation(window.innerWidth)
      if (next === vocabularyModeRef.current) return
      if (panelSelection && (next === 'side' || vocabularyModeRef.current === 'side')) {
        pendingLayoutAnchor.current = captureCurrentReadingAnchor()
        progressSuppressed.current = true
      }
      vocabularyModeRef.current = next
      setVocabularyMode(next)
    }
    window.addEventListener('resize', updateVocabularyMode)
    window.visualViewport?.addEventListener('resize', updateVocabularyMode)
    return () => {
      window.removeEventListener('resize', updateVocabularyMode)
      window.visualViewport?.removeEventListener('resize', updateVocabularyMode)
    }
  }, [data, panelSelection])

  useEffect(() => {
    const pointerQuery = window.matchMedia('(any-pointer: coarse)')
    const updateSelectionActionMode = () => setSelectionActionMode(selectionActionPresentation(window.innerWidth, pointerQuery.matches))
    window.addEventListener('resize', updateSelectionActionMode)
    window.visualViewport?.addEventListener('resize', updateSelectionActionMode)
    pointerQuery.addEventListener('change', updateSelectionActionMode)
    return () => {
      window.removeEventListener('resize', updateSelectionActionMode)
      window.visualViewport?.removeEventListener('resize', updateSelectionActionMode)
      pointerQuery.removeEventListener('change', updateSelectionActionMode)
    }
  }, [])

  useLayoutEffect(() => {
    if (!selectionBarRef.current || selectionActionMode !== 'bar') return
    const bar = selectionBarRef.current
    const updateHeight = () => setSelectionBarHeight(Math.ceil(bar.getBoundingClientRect().height))
    updateHeight()
    const observer = new ResizeObserver(updateHeight)
    observer.observe(bar)
    return () => observer.disconnect()
  }, [selection, selectionActionMode])

  useLayoutEffect(() => {
    if (!selection || selectionActionMode !== 'floating' || !selectionActionRef.current) { setSelectionActionPosition(undefined); return }
    const visual = window.visualViewport
    const toolbarBottom = document.querySelector('.reader-header')?.getBoundingClientRect().bottom ?? 0
    setSelectionActionPosition(positionSelectionAction(selection.rect,
      selectionActionRef.current.getBoundingClientRect(),
      { width: Math.min(visual?.width ?? window.innerWidth, window.innerWidth),
        height: Math.min(visual?.height ?? window.innerHeight, window.innerHeight) }, toolbarBottom) ?? undefined)
  }, [selection, selectionActionMode])

  useEffect(() => {
    let active = true
    progressSuppressed.current = true
    previewOpen.current = false
    vocabularyOpen.current = false
    selectionRef.current = undefined
    clearReadingPlaceCue()
    setSelection(undefined); setSelectionActionPosition(undefined); setSelectionMessage('')
    window.getSelection()?.removeAllRanges()
    setData(null); setLoadError(''); setRequiredReview(undefined); setSaveState('Saved'); setConflict(undefined)
    void readingPositionSync.wait(book.id).then(() => getReader(book.id, chapter.id)).then(result => {
      if (!active) return
      const stored = readStoredProgress(accountId, book.id)
      serverPosition.current = result.position
      draftPosition.current = stored?.position
      const selfAuthoredServer = readingPositionSync.recognizes(book.id, result.position)
      const divergedServer = hasUnsyncedChanges(stored) && result.position && stored?.serverUpdatedAt !== result.position.updatedAt && !selfAuthoredServer ? result.position : undefined
      readingPositionSync.observe(book.id, result.position)
      const initialConflict = stored?.conflict ?? divergedServer
      conflictPosition.current = initialConflict
      setConflict(initialConflict)
      if (initialConflict && stored) {
        writeStoredProgress(accountId, book.id, { ...stored, conflict: initialConflict })
        setSaveState('Progress conflict')
      }
      const requested = intent === 'continue' ? resolveResumePosition(result.position, stored)?.position : undefined
      const validRequested = requested && result.paragraphs.some(paragraph => paragraph.id === requested.paragraphId && requested.textOffset <= paragraph.text.length)
        ? requested : undefined
      setData({ ...result, position: validRequested })
      const opening = result.paragraphs[0]
      if ((intent === 'start' || intent === 'chapter') && opening) {
        queuePosition({ paragraphId: opening.id, readingOrder: opening.readingOrder, textOffset: 0, updatedAt: new Date().toISOString() })
      }
    }).catch(reason => {
      if (!active) return
      if (reason instanceof ApiError && reason.status === 423 && reason.code === 'chapter_locked' && reason.requiredChapterId) {
        setRequiredReview({ id: reason.requiredChapterId, title: reason.requiredChapterTitle })
      }
      setLoadError(reason instanceof Error ? reason.message : 'Could not open this section.')
    })
    return () => { active = false; window.clearTimeout(saveTimer.current); window.clearTimeout(readingPlaceCueTimer.current) }
  }, [accountId, book.id, chapter.id, intent])

  useEffect(() => {
    if (!data) return
    let releaseTimer: number | undefined
    const frame = requestAnimationFrame(() => requestAnimationFrame(() => {
      const position = data.position
      if (position) {
        const element = document.getElementById(`paragraph-${position.paragraphId}`)
        if (element) {
          const length = element.textContent?.length ?? 1
          const rect = element.getBoundingClientRect()
          const target = window.scrollY + rect.top + rect.height * position.textOffset / length - 110
          const previousBehavior = document.documentElement.style.scrollBehavior
          document.documentElement.style.scrollBehavior = 'auto'
          window.scrollTo({ top: Math.max(0, target) })
          document.documentElement.style.scrollBehavior = previousBehavior
        }
      } else window.scrollTo({ top: 0 })
      releaseTimer = window.setTimeout(() => { if (!previewOpen.current && !vocabularyBlocksProgress.current) progressSuppressed.current = false }, 180)
    }))
    return () => { cancelAnimationFrame(frame); if (releaseTimer) window.clearTimeout(releaseTimer) }
  }, [data])

  const visiblePosition = () => {
    if (!data) return undefined
    const candidates = data.paragraphs.map(paragraph => ({ paragraph, element: document.getElementById(`paragraph-${paragraph.id}`) })).filter(item => item.element)
    const visible = candidates.find(item => item.element!.getBoundingClientRect().bottom > 120) ?? candidates.at(-1)
    if (!visible) return undefined
    const rect = visible.element!.getBoundingClientRect()
    const ratio = Math.max(0, Math.min(1, (120 - rect.top) / Math.max(rect.height, 1)))
    return { paragraphId: visible.paragraph.id, readingOrder: visible.paragraph.readingOrder,
      textOffset: Math.min(visible.paragraph.text.length, Math.floor(visible.paragraph.text.length * ratio)), updatedAt: new Date().toISOString() }
  }

  const stagePosition = (position: ReadingPosition) => {
    draftPosition.current = position
    writeStoredProgress(accountId, book.id, { position, serverUpdatedAt: serverPosition.current?.updatedAt, conflict: conflictPosition.current })
  }

  const flushDraft = async () => {
    if (saveInFlight.current || conflictPosition.current || !draftPosition.current) return
    const saving = draftPosition.current
    let flushNewerDraft = false
    saveInFlight.current = true
    setSaveState('Saving')
    try {
      const saved = await readingPositionSync.save(book.id, saving.paragraphId, saving.textOffset, serverPosition.current?.updatedAt)
      serverPosition.current = saved
      if (draftPosition.current === saving) {
        draftPosition.current = saved
        const stored = readStoredProgress(accountId, book.id)
        const storageStillMatches = !stored || (stored.position.paragraphId === saving.paragraphId
          && stored.position.textOffset === saving.textOffset && stored.position.updatedAt === saving.updatedAt)
        if (storageStillMatches) writeStoredProgress(accountId, book.id, { position: saved, serverUpdatedAt: saved.updatedAt })
        setSaveState('Saved')
      } else flushNewerDraft = true
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 409 && reason.current) {
        conflictPosition.current = reason.current
        setConflict(reason.current)
        writeStoredProgress(accountId, book.id, { position: draftPosition.current ?? saving, serverUpdatedAt: serverPosition.current?.updatedAt, conflict: reason.current })
        setSaveState('Progress conflict')
      } else { setSaveState('Couldn’t sync'); flushNewerDraft = draftPosition.current !== saving }
    } finally {
      saveInFlight.current = false
      if (!conflictPosition.current && flushNewerDraft) void flushDraft()
    }
  }

  const queuePosition = (position: ReadingPosition) => {
    stagePosition(position)
    if (!conflictPosition.current) void flushDraft()
  }

  useEffect(() => {
    if (!data) return
    const onScroll = () => {
      if (progressSuppressed.current || previewOpen.current || vocabularyBlocksProgress.current || conflictPosition.current) return
      const latest = visiblePosition()
      if (latest) stagePosition(latest)
      window.clearTimeout(saveTimer.current)
      saveTimer.current = window.setTimeout(() => {
        if (progressSuppressed.current || previewOpen.current || vocabularyBlocksProgress.current || conflictPosition.current) return
        void flushDraft()
      }, 650)
    }
    window.addEventListener('scroll', onScroll, { passive: true })
    const persistBeforeExit = () => {
      if (progressSuppressed.current || previewOpen.current || vocabularyBlocksProgress.current || conflictPosition.current) return
      const latest = visiblePosition()
      if (latest) stagePosition(latest)
    }
    const onVisibilityChange = () => { if (document.visibilityState === 'hidden') persistBeforeExit() }
    window.addEventListener('pagehide', persistBeforeExit)
    document.addEventListener('visibilitychange', onVisibilityChange)
    return () => {
      persistBeforeExit()
      window.removeEventListener('scroll', onScroll)
      window.removeEventListener('pagehide', persistBeforeExit)
      document.removeEventListener('visibilitychange', onVisibilityChange)
      window.clearTimeout(saveTimer.current)
    }
  }, [book.id, data])

  useEffect(() => {
    let settleTimer: number | undefined
    let selecting = false
    let lastPointerType = 'mouse'
    const prepareActionUpdate = () => setSelectionActionPosition(undefined)
    const captureSelection = () => {
      if ((vocabularyOpen.current && vocabularyModeRef.current !== 'side') || !articleRef.current) return
      const browserSelection = window.getSelection()
      if (!browserSelection || browserSelection.rangeCount === 0 || browserSelection.isCollapsed) {
        clearSelectionAction()
        setSelectionMessage('')
        return
      }
      const result = selectionAnchor(browserSelection.getRangeAt(0), articleRef.current)
      if (result.anchor) {
        clearReadingPlaceCue()
        selectionRef.current = result.anchor
        setSelection(result.anchor)
      } else clearSelectionAction()
      setSelectionMessage(result.error ?? '')
    }
    const scheduleCapture = (delay?: number) => {
      window.clearTimeout(settleTimer)
      prepareActionUpdate()
      settleTimer = window.setTimeout(captureSelection, delay ?? (lastPointerType === 'touch' ? 280 : 90))
    }
    const onPointerDown = (event: PointerEvent) => {
      if (!articleRef.current?.contains(event.target as Node)) return
      clearReadingPlaceCue()
      selecting = true; lastPointerType = event.pointerType || 'mouse'; window.clearTimeout(settleTimer); prepareActionUpdate()
    }
    const onPointerEnd = () => {
      if (!selecting) return
      selecting = false; scheduleCapture()
    }
    const onSelectionChange = () => {
      if (vocabularyOpen.current && vocabularyModeRef.current !== 'side') return
      if (selecting) { window.clearTimeout(settleTimer); prepareActionUpdate(); return }
      scheduleCapture()
    }
    const onViewportChange = () => scheduleCapture(lastPointerType === 'touch' ? 220 : 80)
    document.addEventListener('pointerdown', onPointerDown, true)
    document.addEventListener('pointerup', onPointerEnd, true)
    document.addEventListener('pointercancel', onPointerEnd, true)
    document.addEventListener('selectionchange', onSelectionChange)
    window.addEventListener('scroll', onViewportChange, { passive: true })
    window.addEventListener('resize', onViewportChange)
    window.visualViewport?.addEventListener('resize', onViewportChange)
    window.visualViewport?.addEventListener('scroll', onViewportChange)
    return () => {
      window.clearTimeout(settleTimer)
      document.removeEventListener('pointerdown', onPointerDown, true)
      document.removeEventListener('pointerup', onPointerEnd, true)
      document.removeEventListener('pointercancel', onPointerEnd, true)
      document.removeEventListener('selectionchange', onSelectionChange)
      window.removeEventListener('scroll', onViewportChange)
      window.removeEventListener('resize', onViewportChange)
      window.visualViewport?.removeEventListener('resize', onViewportChange)
      window.visualViewport?.removeEventListener('scroll', onViewportChange)
      window.getSelection()?.removeAllRanges()
    }
  }, [])

  const keepLocalProgress = async () => {
    const local = draftPosition.current
    const remote = conflictPosition.current
    if (!local || !remote) return
    setSaveState('Saving')
    try {
      const saved = await readingPositionSync.resolve(book.id, local.paragraphId, local.textOffset, remote.updatedAt)
      serverPosition.current = saved; draftPosition.current = saved; conflictPosition.current = undefined
      writeStoredProgress(accountId, book.id, { position: saved, serverUpdatedAt: saved.updatedAt })
      setConflict(undefined); setSaveState('Saved')
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 409 && reason.current) {
        conflictPosition.current = reason.current; setConflict(reason.current)
        writeStoredProgress(accountId, book.id, { position: local, serverUpdatedAt: remote.updatedAt, conflict: reason.current })
        setSaveState('Progress conflict')
      } else setSaveState('Couldn’t sync')
    }
  }

  const useServerProgress = () => {
    const remote = conflictPosition.current
    if (!remote) return
    writeStoredProgress(accountId, book.id, { position: remote, serverUpdatedAt: remote.updatedAt })
    readingPositionSync.adopt(book.id, remote)
    serverPosition.current = remote; draftPosition.current = remote; conflictPosition.current = undefined
    setConflict(undefined); setSaveState('Saved'); onUseServerPosition(remote)
  }

  const openPreview = (page: number) => {
    progressSuppressed.current = true; previewOpen.current = true; setPreviewPage(page)
  }
  const closePreview = () => {
    setPreviewPage(null); previewOpen.current = false
    window.setTimeout(() => { if (!vocabularyBlocksProgress.current) progressSuppressed.current = false }, 180)
  }

  const runVocabularyRequest = async (operation: () => Promise<VocabularyLookup>) => {
    const requestId = vocabularyRequest.current.begin()
    setVocabularyLoading(true); setVocabularyError(''); setVocabularyErrorCode(undefined); setVocabularyErrorSource(undefined)
    try {
      const result = await operation()
      if (vocabularyRequest.current.isCurrent(requestId) && vocabularyOpen.current) setVocabularyLookup(result)
    } catch (reason) {
      if (vocabularyRequest.current.isCurrent(requestId) && vocabularyOpen.current) {
        setVocabularyError(reason instanceof Error ? reason.message : 'The explanation could not be requested.')
        if (reason instanceof ApiError) {
          setVocabularyErrorCode(reason.code)
          setVocabularyErrorSource({ sentence: reason.sourceSentence, page: reason.sourcePage })
        }
      }
    } finally {
      if (vocabularyRequest.current.isCurrent(requestId) && vocabularyOpen.current) setVocabularyLoading(false)
    }
  }

  const explainSelection = (captured = selection) => {
    if (!captured || vocabularyLoading) return
    clearReadingPlaceCue()
    const openingSidePanel = vocabularyModeRef.current === 'side' && !panelSelection
    const anchor = captureLayoutAnchor(captured.paragraphId, captured.startOffset, captured.endOffset)
    if (anchor) pendingLayoutAnchor.current = anchor
    if (openingSidePanel || vocabularyModeRef.current !== 'side') progressSuppressed.current = true
    vocabularyOpen.current = true
    setPanelSelection(captured); setVocabularyLookup(undefined); setVocabularyError(''); setVocabularyErrorCode(undefined); setVocabularyErrorSource(undefined)
    selectionRef.current = undefined
    setSelection(undefined); setSelectionActionPosition(undefined)
    window.getSelection()?.removeAllRanges()
    void runVocabularyRequest(() => explainVocabulary(book.id, captured))
  }

  const dismissSelection = () => {
    clearSelectionAction(true)
    setSelectionMessage('')
  }

  const closeVocabulary = () => {
    const closedOccurrence = panelSelection
    const closingSidePanel = vocabularyModeRef.current === 'side'
    if (closingSidePanel) {
      pendingLayoutAnchor.current = captureCurrentReadingAnchor()
      progressSuppressed.current = true
    }
    vocabularyRequest.current.invalidate()
    selectionRef.current = undefined
    setPanelSelection(undefined); setSelection(undefined); setVocabularyLookup(undefined); setVocabularyError(''); setVocabularyErrorCode(undefined); setVocabularyErrorSource(undefined); setVocabularyLoading(false)
    vocabularyOpen.current = false
    if (closedOccurrence) showReadingPlaceCue(closedOccurrence)
    if (!closingSidePanel || !pendingLayoutAnchor.current)
      window.setTimeout(() => { if (!previewOpen.current) progressSuppressed.current = false }, 180)
  }

  const retryGeneration = () => {
    if (!panelSelection || vocabularyLoading) return
    void runVocabularyRequest(() => vocabularyLookup?.lookupId
      ? retryVocabularyGeneration(book.id, vocabularyLookup.lookupId)
      : explainVocabulary(book.id, panelSelection))
  }
  const checkLookup = () => {
    if (vocabularyLookup?.lookupId && !vocabularyLoading)
      void runVocabularyRequest(() => getVocabularyLookup(book.id, vocabularyLookup.lookupId))
  }
  const retrySave = () => {
    if (vocabularyLookup?.recoveryToken && !vocabularyLoading)
      void runVocabularyRequest(() => retryVocabularySave(book.id, vocabularyLookup.recoveryToken!))
  }

  const openVocabularyNotes = () => {
    const current = visiblePosition()
    if (current && !progressSuppressed.current && !conflictPosition.current) queuePosition(current)
    onOpenVocabulary(current ?? draftPosition.current)
  }
  const changeFont = (amount: number) => {
    const value = Math.min(28, Math.max(16, fontSize + amount)); setFontSize(value); localStorage.setItem('margin:font-size', String(value))
  }
  const changeTheme = (value: Theme) => { setTheme(value); localStorage.setItem('margin:theme', value) }

  if (!data) return <div className="reader-screen theme-warm">
    <header className="reader-header"><button className="back" onClick={onBack}>← <span>Back to contents</span></button><div className="reader-title"><strong>{chapter.title}</strong><span>{book.title}</span></div></header>
    <main className="reader-state" aria-live="polite">
      <h1>{requiredReview ? 'This chapter is locked' : loadError ? 'Couldn’t open this chapter' : 'Opening this chapter…'}</h1>
      <p>{loadError || 'Restoring your saved reading place.'}</p>
      {(loadError || requiredReview) && <div className="practice-actions"><button className="secondary-button" onClick={onBack}>Back to contents</button>{requiredReview && <button className="primary" onClick={() => onRequiredReview(requiredReview.id)}>Review {requiredReview.title ?? 'the required chapter'}</button>}</div>}
    </main>
  </div>
  const activeSelection = selection && (!panelSelection || vocabularyMode === 'side') ? selection : undefined
  return <div className={`reader-screen theme-${theme}${panelSelection && vocabularyMode === 'side' ? ' vocabulary-side-open' : ''}${activeSelection && selectionActionMode === 'bar' ? ' selection-bar-open' : ''}`}
    style={activeSelection && selectionActionMode === 'bar' ? { '--selection-bar-space': `${selectionBarHeight}px` } as React.CSSProperties : undefined}>
    <header className="reader-header">
      <button className="back" onClick={onBack}>← <span>Contents</span></button>
      <div className="reader-title"><strong>{chapter.title}</strong><span>{book.title}</span></div>
      <div className="reader-controls" aria-label="Reading display controls">
        <button className="reader-notes" onClick={openVocabularyNotes}>Notes</button>
        <button onClick={() => changeFont(-1)} aria-label="Decrease text size">A−</button><button onClick={() => changeFont(1)} aria-label="Increase text size">A+</button>
        <label className="theme-control"><span className="sr-only">Color theme</span><select value={theme} onChange={event => changeTheme(event.target.value as Theme)}><option value="light">Light</option><option value="warm">Warm</option><option value="dark">Dark</option></select></label>
      </div>
    </header>
    <main className="reading-column">
      <div className="reading-heading"><p className="eyebrow">{chapter.kind === 'chapter' ? 'Adjustable extracted text' : chapter.kind.replace(/([A-Z])/g, ' $1')}</p><h1>{chapter.title}</h1><p>PDF pages {chapter.startPage}–{chapter.endPage} · Use page markers to check the original</p></div>
      <article ref={articleRef} className="prose" style={{ '--reader-size': `${fontSize}px` } as React.CSSProperties}>
        {data.paragraphs.map((paragraph, index) => <div className="paragraph-wrap" key={paragraph.id} id={`paragraph-${paragraph.id}`}>
          {(() => {
            const openParts = readingPlaceCueParts(paragraph.text, paragraph.id, panelSelection)
            const cueParts = readingPlaceCueParts(paragraph.text, paragraph.id, readingPlaceCue)
            const parts = openParts ?? cueParts
            return <p data-paragraph-id={paragraph.id} data-page-number={paragraph.pageNumber} tabIndex={cueParts ? -1 : undefined}>{parts
              ? <>{parts.before}<mark className={`lookup-highlight${cueParts ? ' reading-place-cue' : ''}`}>{parts.selected}</mark>{parts.after}</>
              : paragraph.text}</p>
          })()}{(index === 0 || paragraph.pageNumber !== data.paragraphs[index - 1].pageNumber) && <button className="page-reference" onClick={() => openPreview(paragraph.pageNumber)} aria-label={`Preview original PDF at page ${paragraph.pageNumber}`}>p. {paragraph.pageNumber} ↗</button>}
        </div>)}
      </article>
      {requiresChapterReview(chapter) && book.contentsOrigin !== 'continuous' && <div className="review-invitation"><p className="eyebrow">Understanding check</p><h2>Finished this section?</h2><p>Answer three short questions and summarise the key ideas in your own words.</p><button className="primary" onClick={onReview}>{book.contentsOrigin === 'appCreated' ? 'Review this section' : 'Review this chapter'}</button></div>}
    </main>
    {activeSelection && selectionActionMode === 'floating' && <button ref={selectionActionRef} className={`explain-selection explain-${selectionActionPosition?.placement ?? 'above'}`}
      style={selectionActionPosition ? { left: selectionActionPosition.left, top: selectionActionPosition.top } : { visibility: 'hidden' }}
      onPointerDown={event => event.preventDefault()} onClick={() => explainSelection(activeSelection)}>
      {activeSelection.expandedFrom ? `Explain “${activeSelection.selectedText}”` : 'Explain'}
    </button>}
    {activeSelection && selectionActionMode === 'bar' && <aside ref={selectionBarRef} className="mobile-selection-bar" role="toolbar" aria-label="Selected text actions">
      <span className="mobile-selection-text"><span className="sr-only">Selected text: </span>{activeSelection.selectedText}</span>
      <button className="mobile-selection-explain" onPointerDown={event => event.preventDefault()} onClick={() => explainSelection(activeSelection)}>Explain</button>
      <button className="mobile-selection-dismiss" aria-label="Dismiss selection" onPointerDown={event => event.preventDefault()} onClick={dismissSelection}>×</button>
    </aside>}
    {selectionMessage && !selection && <div className="selection-message" role="status">{selectionMessage}</div>}
    {conflict && <aside className="sync-conflict" role="alert"><strong>Your reading position has changed since this view was loaded.</strong><span>Your place on this device is still saved locally.</span><div><button className="text-button" onClick={useServerProgress}>Use saved progress</button><button className="primary" onClick={() => void keepLocalProgress()}>Keep this device’s place</button></div></aside>}
    <div className={`save-state ${saveState === 'Couldn’t sync' || saveState === 'Progress conflict' ? 'save-error' : ''}`} aria-live="polite"><span />{saveState}</div>
    {panelSelection && <VocabularyPanel selection={panelSelection} lookup={vocabularyLookup} loading={vocabularyLoading} requestError={vocabularyError}
      requestErrorCode={vocabularyErrorCode} errorSource={vocabularyErrorSource}
      onClose={closeVocabulary} onRetryGeneration={retryGeneration} onCheckStatus={checkLookup} onRetrySave={retrySave} onPreviewSource={openPreview} />}
    {previewPage !== null && <Suspense fallback={null}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={closePreview} /></Suspense>}
  </div>
}
