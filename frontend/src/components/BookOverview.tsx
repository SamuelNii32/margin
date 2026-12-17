import { lazy, Suspense, useEffect, useMemo, useState } from 'react'
import { getBook, getChapterCandidates, getParagraphLocation, getParagraphs, getReadingSectionProposal, replaceChapters, useContinuousReading } from '../api'
import { contentsUiCopy } from '../contentsUi'
import { migrateLegacyBookDeviceState } from '../auth'
import { migrateLegacyStoredProgress, readLegacyStoredProgress, readStoredProgress, resumeTarget, startChapter, writeStoredProgress } from '../readingProgress'
import type { BookDetail, Chapter, ChapterCandidate, Paragraph, ParagraphPage, ReadingIntent, ReadingPosition, ReadingSectionKind, ReadingSectionProposal } from '../types'

const PdfPreview = lazy(() => import('./PdfPreview'))

interface Props { bookId: string; accountId: string; onBack: () => void; onRecover: () => void; onRead: (book: BookDetail, chapter: Chapter, intent: ReadingIntent, position?: ReadingPosition) => void; onVocabulary: () => void }
interface Boundary { title: string; startParagraphId: string; readingOrder: number; startPage: number; kind: ReadingSectionKind; hierarchyLevel: number }
interface ContentsGroup<T> { label?: string; section?: T; entries: T[] }
type DraftMode = 'edit' | 'redetect' | 'sections' | null

const kindLabels: Record<ReadingSectionKind, string> = {
  frontMatter: 'Front matter',
  part: 'Part / section',
  chapter: 'Chapter',
  backMatter: 'Back matter',
}

const introductoryTitle = /^(introduction|introductory note|preface|foreword|prologue)\b/i

function entryDisplayTitle(title: string) {
  return title.trim() || 'Title unavailable'
}

function candidateBoundaries(candidates: ChapterCandidate[]) {
  return candidates.filter(item => item.recommended).map(item => ({
    title: item.title,
    startParagraphId: item.startParagraphId,
    readingOrder: item.startReadingOrder,
    startPage: item.startPage,
    kind: item.suggestedKind,
    hierarchyLevel: item.hierarchyLevel,
  }))
}

function groupContents<T extends { kind: ReadingSectionKind; title: string; parentSectionTitle?: string }>(entries: T[]) {
  const groups: ContentsGroup<T>[] = []
  let current: ContentsGroup<T> = { entries: [] }

  const finishCurrent = () => {
    if (current.section || current.entries.length > 0) groups.push(current)
  }

  for (const entry of entries) {
    if (entry.kind === 'part') {
      finishCurrent()
      current = { label: entry.title, section: entry, entries: [] }
      continue
    }

    const parentLabel = entry.parentSectionTitle?.trim()
    if (parentLabel && parentLabel !== current.label) {
      finishCurrent()
      current = { label: parentLabel, entries: [] }
    }
    current.entries.push(entry)
  }

  finishCurrent()
  return groups
}

export function BookOverview({ bookId, accountId, onBack, onRecover, onRead, onVocabulary }: Props) {
  const [book, setBook] = useState<BookDetail | null>(null)
  const [candidates, setCandidates] = useState<ChapterCandidate[]>([])
  const [editing, setEditing] = useState(false)
  const [adjusting, setAdjusting] = useState(false)
  const [loadingCandidates, setLoadingCandidates] = useState(false)
  const [boundaries, setBoundaries] = useState<Boundary[]>([])
  const [manualOpen, setManualOpen] = useState(false)
  const [paragraphs, setParagraphs] = useState<ParagraphPage | null>(null)
  const [query, setQuery] = useState('')
  const [pdfPage, setPdfPage] = useState('')
  const [resultPage, setResultPage] = useState(1)
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [error, setError] = useState('')
  const [saving, setSaving] = useState(false)
  const [draftInitialized, setDraftInitialized] = useState(false)
  const [candidatesLoaded, setCandidatesLoaded] = useState(false)
  const [draftMode, setDraftMode] = useState<DraftMode>(null)
  const [candidateLoadFailed, setCandidateLoadFailed] = useState(false)
  const [confirmingContinuous, setConfirmingContinuous] = useState(false)
  const [switchingContinuous, setSwitchingContinuous] = useState(false)
  const [continuousFailed, setContinuousFailed] = useState(false)
  const [showDetectExplanation, setShowDetectExplanation] = useState(false)
  const [sectionProposal, setSectionProposal] = useState<ReadingSectionProposal[]>([])
  const [loadingSections, setLoadingSections] = useState(false)

  useEffect(() => {
    let active = true
    setBook(null); setEditing(false); setAdjusting(false); setCandidates([]); setBoundaries([]); setDraftInitialized(false); setCandidatesLoaded(false); setDraftMode(null); setCandidateLoadFailed(false); setConfirmingContinuous(false); setSwitchingContinuous(false); setContinuousFailed(false); setShowDetectExplanation(false); setSectionProposal([]); setLoadingSections(false); setError('')
    void getBook(bookId).then(async result => {
      migrateLegacyBookDeviceState(accountId, bookId)
      migrateLegacyStoredProgress(accountId, bookId)
      const legacy = readLegacyStoredProgress(accountId, bookId)
      if (legacy) {
        try {
          const location = await getParagraphLocation(bookId, legacy.position.paragraphId)
          if (legacy.position.textOffset <= location.textLength) {
            writeStoredProgress(accountId, bookId, { ...legacy, position: { ...legacy.position, readingOrder: location.readingOrder } })
          }
        } catch { /* Keep an unresolved local draft intact if its paragraph cannot be resolved. */ }
      }
      if (active) setBook(result)
    }).catch(reason => { if (active) setError(reason.message) })
    return () => { active = false }
  }, [accountId, bookId])

  const sortedBoundaries = useMemo(() => [...boundaries].sort((a, b) => a.readingOrder - b.readingOrder), [boundaries])

  const loadCandidates = async (initializeFromDetection: boolean) => {
    setLoadingCandidates(true); setCandidateLoadFailed(false); setError('')
    try {
      const detected = await getChapterCandidates(bookId)
      setCandidates(detected)
      if (initializeFromDetection) setBoundaries(candidateBoundaries(detected))
      setCandidatesLoaded(true)
    } catch (reason) {
      setCandidateLoadFailed(true)
      setError(reason instanceof Error ? reason.message : 'Could not detect chapter suggestions. Your saved contents have not changed.')
    } finally { setLoadingCandidates(false) }
  }

  const beginEditing = async () => {
    if (!book) return
    setEditing(true); setAdjusting(false); setConfirmingContinuous(false); setContinuousFailed(false); setError('')
    const switchingToOrdinaryEdit = draftMode !== 'edit'
    if (!draftInitialized || switchingToOrdinaryEdit) {
      const saved = book.chapters.map(chapter => ({
        title: chapter.title, startParagraphId: chapter.startParagraphId, readingOrder: chapter.startReadingOrder,
        startPage: chapter.startPage, kind: chapter.kind, hierarchyLevel: chapter.hierarchyLevel,
      }))
      setBoundaries(book.contentsOrigin !== 'unconfirmed' ? saved : [])
      setDraftInitialized(true)
      setDraftMode('edit')
    }
    if (!switchingToOrdinaryEdit && (candidatesLoaded || loadingCandidates)) return
    await loadCandidates(book.contentsOrigin === 'unconfirmed')
  }

  const beginRedetection = async () => {
    if (!book || loadingCandidates) return
    setEditing(true); setAdjusting(false); setDraftMode('redetect'); setDraftInitialized(true)
    setCandidates([]); setBoundaries([]); setCandidatesLoaded(false); setCandidateLoadFailed(false)
    setConfirmingContinuous(false); setContinuousFailed(false); setManualOpen(false); setShowDetectExplanation(false); setSectionProposal([]); setError('')
    await loadCandidates(true)
  }

  const cancelEditing = () => { setEditing(false); setAdjusting(false); setConfirmingContinuous(false); setContinuousFailed(false); setShowDetectExplanation(false); setError('') }

  const createReadingSections = async () => {
    setLoadingSections(true); setError('')
    try {
      const proposal = await getReadingSectionProposal(bookId)
      setSectionProposal(proposal); setDraftMode('sections'); setConfirmingContinuous(false)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not create reading sections. Your saved contents have not changed.') }
    finally { setLoadingSections(false) }
  }

  const useReadingSections = async () => {
    if (sectionProposal.length === 0) return
    setSaving(true); setError('')
    try {
      const updated = await replaceChapters(bookId, sectionProposal.map(section => ({
        title: section.title, startParagraphId: section.startParagraphId, kind: 'chapter', hierarchyLevel: 0,
      })), 'appCreated')
      setBook(updated); setEditing(false); setAdjusting(false); setSectionProposal([]); setBoundaries([]); setDraftMode(null)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save reading sections. Your proposal is still here for retry.') }
    finally { setSaving(false) }
  }

  const toggleCandidate = (candidate: ChapterCandidate) => {
    setBoundaries(current => current.some(item => item.startParagraphId === candidate.startParagraphId)
      ? current.filter(item => item.startParagraphId !== candidate.startParagraphId)
      : [...current, {
        title: candidate.title, startParagraphId: candidate.startParagraphId, readingOrder: candidate.startReadingOrder,
        startPage: candidate.startPage, kind: candidate.suggestedKind, hierarchyLevel: candidate.hierarchyLevel,
      }])
  }

  const updateBoundary = (paragraphId: string, change: Partial<Boundary>) => {
    setBoundaries(items => items.map(item => item.startParagraphId === paragraphId ? { ...item, ...change } : item))
  }

  const addManual = (paragraph: Paragraph) => {
    if (boundaries.some(item => item.startParagraphId === paragraph.id)) return
    const shortTitle = paragraph.text.length > 80 ? `${paragraph.text.slice(0, 77)}…` : paragraph.text
    setBoundaries(current => [...current, {
      title: shortTitle, startParagraphId: paragraph.id, readingOrder: paragraph.readingOrder,
      startPage: paragraph.pageNumber, kind: 'chapter', hierarchyLevel: 0,
    }])
  }

  const searchParagraphs = async (page = 1) => {
    setError(''); setResultPage(page)
    try { setParagraphs(await getParagraphs(bookId, { query: query.trim() || undefined, pdfPage: pdfPage ? Number(pdfPage) : undefined, page, pageSize: 20 })) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not search extracted text.') }
  }

  const save = async () => {
    if (sortedBoundaries.length === 0) { setError('Include at least one chapter. Unselected content remains attached to the nearest included entry.'); return }
    if (!sortedBoundaries.some(item => item.kind === 'chapter')) { setError('Classify at least one included entry as a chapter.'); return }
    setSaving(true); setError('')
    try {
      const origin = draftMode === 'edit' && book?.contentsOrigin !== 'unconfirmed' ? 'manual' : 'detected'
      const updated = await replaceChapters(bookId, sortedBoundaries.map(({ title, startParagraphId, kind, hierarchyLevel }) => ({ title, startParagraphId, kind, hierarchyLevel })), origin)
      setBook(updated); setEditing(false); setAdjusting(false); setManualOpen(false); setDraftInitialized(false); setCandidatesLoaded(false); setCandidates([])
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save contents. Your proposed changes are still here for retry.') }
    finally { setSaving(false) }
  }

  const confirmContinuousReading = async () => {
    setSwitchingContinuous(true); setContinuousFailed(false); setError('')
    try {
      const updated = await useContinuousReading(bookId)
      setBook(updated); setEditing(false); setAdjusting(false); setManualOpen(false); setDraftInitialized(false); setCandidatesLoaded(false); setCandidates([]); setBoundaries([]); setDraftMode(null); setConfirmingContinuous(false)
    } catch (reason) {
      setContinuousFailed(true)
      setError(reason instanceof Error ? reason.message : 'Could not switch to continuous reading. Your saved contents have not changed; you can try again.')
    } finally { setSwitchingContinuous(false) }
  }

  if (!book) return <div className="shell overview-shell">
    <header className="sub-header overview-header"><button className="back" onClick={onRecover}>← <span>My books</span></button><span className="wordmark">Margin</span><span aria-hidden="true" /></header>
    <main className="center-state">
      <p role={error ? 'alert' : 'status'}>{error || 'Opening book…'}</p>
      {error && <button className="primary" onClick={onRecover}>My books</button>}
    </main>
  </div>
  const contentsConfirmed = book.contentsOrigin !== 'unconfirmed'
  const contentsCopy = contentsUiCopy(contentsConfirmed)
  const learningChapterCount = sortedBoundaries.filter(item => item.kind === 'chapter').length
  const draftIntroductions = sortedBoundaries.filter(item => item.kind === 'frontMatter' && introductoryTitle.test(item.title.trim()))
  const draftOpeningPages = sortedBoundaries.filter(item => item.kind === 'frontMatter' && !introductoryTitle.test(item.title.trim()))
  const draftAdditionalMaterial = sortedBoundaries.filter(item => item.kind === 'backMatter')
  const draftGroups = groupContents(sortedBoundaries.filter(item => item.kind === 'chapter' || item.kind === 'part'))
  const savedIntroductions = book.chapters.filter(item => item.kind === 'frontMatter' && introductoryTitle.test(item.title.trim()))
  const savedOpeningPages = book.chapters.filter(item => item.kind === 'frontMatter' && !introductoryTitle.test(item.title.trim()))
  const savedAdditionalMaterial = book.chapters.filter(item => item.kind === 'backMatter')
  const savedGroups = groupContents(book.chapters.filter(item => item.kind === 'chapter' || item.kind === 'part'))
  const canSaveContents = !saving && learningChapterCount > 0
  const noReliableDetectedChapters = (draftMode === 'redetect' || (!contentsConfirmed && draftMode === 'edit')) && candidatesLoaded && !loadingCandidates
    && candidates.every(item => !item.recommended || item.suggestedKind !== 'chapter')
    && learningChapterCount === 0
  const start = startChapter(book)
  const resume = resumeTarget(book, readStoredProgress(accountId, book.id))
  const savedOriginLabel = book.contentsOrigin === 'appCreated'
    ? 'Margin-created reading sections — not the author’s chapters'
    : book.contentsOrigin === 'manual' ? 'Manually arranged contents'
      : book.contentsOrigin === 'continuous' ? 'Continuous reading' : null

  const readFullBook = () => {
    const fullBook = book.chapters[0]
    if (fullBook) onRead(book, fullBook, 'chapter')
  }

  const draftEntry = (boundary: Boundary) => <li className={`contents-row section-${boundary.kind}`} key={boundary.startParagraphId}>
    <strong className={!boundary.title.trim() ? 'contents-untitled' : undefined}>{entryDisplayTitle(boundary.title)}</strong>
    <button className="source-page" onClick={() => setPreviewPage(boundary.startPage)} aria-label={`Preview ${entryDisplayTitle(boundary.title)} in the original PDF on page ${boundary.startPage}`}>p. {boundary.startPage}</button>
  </li>

  const savedEntry = (chapter: Chapter) => <li className={`contents-row section-${chapter.kind}`} key={chapter.id}>
    <button className={`contents-title${chapter.title.trim() ? '' : ' contents-untitled'}`} onClick={() => onRead(book, chapter, 'chapter')}>{entryDisplayTitle(chapter.title)}</button>
    <button className="source-page" onClick={() => setPreviewPage(chapter.startPage)} aria-label={`Preview ${entryDisplayTitle(chapter.title)} in the original PDF on page ${chapter.startPage}`}>p. {chapter.startPage}</button>
  </li>

  return <div className="shell overview-shell">
    <header className="sub-header overview-header"><button className="back" onClick={onBack}>← <span>My books</span></button><span className="wordmark">Margin</span><span aria-hidden="true" /></header>
    <main className="overview">
      <section className="book-hero">
        <p className="eyebrow">{book.pageCount} pages · extracted text</p>
        <h1>{book.title}</h1>
        <div className="book-source"><span>{book.originalFileName}</span><button className="text-button" onClick={() => setPreviewPage(1)}>View original PDF</button></div>
        {book.status === 'ready' && contentsConfirmed && (resume || start) && <div className="reading-action">
          <button className="primary" onClick={() => resume ? onRead(book, resume.chapter, 'continue', resume.position) : start && onRead(book, start, 'start')}>
            {resume ? 'Continue reading' : 'Start reading'} <span>→</span>
          </button>
          <button className="secondary-button" onClick={onVocabulary}>Vocabulary notes</button>
          <small>{resume ? `Resume in ${resume.chapter.title}${resume.source === 'local' ? ' from this device' : ''}` : `Begin with ${start?.title}`}</small>
        </div>}
      </section>

      {error && <div className="notice error" role="alert">{error}</div>}
      <section className="chapter-section">
        <div className="section-heading"><div><p className="eyebrow">Book structure</p><h2>Contents</h2></div>
          <div className="contents-heading-actions">
            {!editing && book.status === 'ready' && contentsConfirmed && <><button className="contents-edit" onClick={() => void beginEditing()}>Edit saved contents</button><button className="text-button" onClick={() => setShowDetectExplanation(true)}>Detect chapters again</button></>}
            {editing && <button className="contents-edit" onClick={cancelEditing}>Cancel</button>}
          </div>
        </div>

        {showDetectExplanation && !editing && <div className="notice detect-explanation" role="dialog" aria-label="Detect chapters again"><p><strong>Detect chapters again?</strong> Your saved contents stay unchanged until you review and save a replacement.</p><div><button className="text-button" onClick={() => setShowDetectExplanation(false)}>Cancel</button><button className="secondary-button" onClick={() => void beginRedetection()}>Detect chapters again</button></div></div>}

        {book.status === 'ready' && !contentsConfirmed && !editing && <div className="contents-confirmation">
          <div><p className="eyebrow">Choose how to read</p><h3>Review the chapters or start now</h3><p>Review chapters to check the detected structure before saving it, or read the full book without saving chapters.</p></div>
          <div className="contents-choice-actions"><button className="primary" onClick={() => void beginEditing()}>Review chapters</button>{book.chapters[0] && <button className="secondary-button" onClick={readFullBook}>Read full book</button>}<button className="text-button" onClick={onVocabulary}>Vocabulary notes</button></div>
        </div>}

        {!editing ? !contentsConfirmed ? null : <div className="saved-contents">
          {savedOriginLabel && <p className="contents-origin-label">{savedOriginLabel}</p>}
          {savedOpeningPages.length > 0 && <details className="matter-group"><summary>Opening pages <span>{savedOpeningPages.length}</span></summary><ol>{savedOpeningPages.map(savedEntry)}</ol></details>}
          {savedIntroductions.length > 0 && <ol className="contents-list introduction-list">{savedIntroductions.map(savedEntry)}</ol>}
          <div className="chapter-groups">{savedGroups.map((group, index) => <section className="contents-group" key={group.section?.id ?? `${group.label ?? 'chapters'}-${index}`}>
            {group.label && <div className="contents-group-label">{group.section ? <button className="section-title-action" onClick={() => onRead(book, group.section!, 'chapter')} aria-label={`Read section text for ${group.label}`}>{group.label}</button> : <span>{group.label}</span>}{group.section && <button className="source-page" onClick={() => setPreviewPage(group.section!.startPage)} aria-label={`Preview ${group.label} in the original PDF on page ${group.section.startPage}`}>p. {group.section.startPage}</button>}</div>}
            {group.entries.length > 0 && <ol className="contents-list">{group.entries.map(savedEntry)}</ol>}
          </section>)}</div>
          {savedAdditionalMaterial.length > 0 && <details className="matter-group additional-material"><summary>Additional material <span>{savedAdditionalMaterial.length}</span></summary><ol>{savedAdditionalMaterial.map(savedEntry)}</ol></details>}
        </div> : draftMode === 'sections' ? <div className="boundary-editor section-proposal">
          <div className="confirmation-toolbar"><div><p className="eyebrow">Reading sections</p><h3>Margin-created reading sections</h3></div><div className="confirmation-actions"><button className="text-button" onClick={() => setDraftMode('redetect')}>Back</button><button className="primary" onClick={() => void useReadingSections()} disabled={saving || sectionProposal.length === 0}>{saving ? 'Saving…' : 'Use these sections'}</button></div></div>
          <p>Margin can divide this book into shorter reading sections. These are not the author’s chapters. This changes navigation only; it does not improve poor extracted text.</p>
          {contentsConfirmed && <div className="notice">Using these sections will replace your saved contents only after you confirm. Your reading position is preserved.</div>}
          <ol className="section-proposal-list">{sectionProposal.map(section => <li className="contents-row" key={section.startParagraphId}><strong>{section.title}</strong><span>About {section.approximateWordCount.toLocaleString()} words · PDF pages {section.startPage}–{section.endPage}</span><button className="source-page" onClick={() => setPreviewPage(section.startPage)}>Preview</button></li>)}</ol>
        </div> : <div className="boundary-editor">
          <div className="editor-help"><h3>{draftMode === 'redetect' ? 'Re-detect contents' : contentsCopy.editorHeading}</h3><p>{learningChapterCount} learning {learningChapterCount === 1 ? 'chapter' : 'chapters'} found. {draftMode === 'redetect' ? 'Your saved contents remain unchanged until you confirm a replacement.' : 'Nothing is stored until you confirm.'}</p></div>

          {!adjusting ? <section className="compact-confirmation" aria-labelledby="included-chapters-heading">
            <div className="confirmation-toolbar">
              <div><p className="eyebrow">Chapter proposal</p><h3 id="included-chapters-heading">Confirm contents</h3></div>
              <div className="confirmation-actions">
                <button className="text-button" onClick={() => setAdjusting(true)}>Adjust chapters</button>
                {noReliableDetectedChapters
                  ? null
                  : <button className="primary" onClick={() => void save()} disabled={!canSaveContents}>{saving ? 'Saving…' : contentsCopy.saveAction}</button>}
              </div>
            </div>

            {loadingCandidates && sortedBoundaries.length === 0 && <div className="notice" role="status">Detecting chapter suggestions…</div>}
            {candidateLoadFailed && <div className="notice recovery-notice"><strong>Chapter detection could not be loaded.</strong><p>Your saved contents have not changed.</p><button className="secondary-button" onClick={() => void loadCandidates(draftMode === 'redetect' || !contentsConfirmed)} disabled={loadingCandidates}>Retry detection</button></div>}
            {!candidateLoadFailed && noReliableDetectedChapters && <div className="notice recovery-notice"><strong>Margin couldn’t reliably detect chapters.</strong><p>You can read the full book now or create shorter reading sections. Reading sections are created by Margin and are not the author’s chapters.</p><div className="recovery-actions">{!contentsConfirmed && book.chapters[0] ? <button className="primary" onClick={readFullBook}>Read full book</button> : <button className="primary" onClick={() => { setConfirmingContinuous(true); setContinuousFailed(false) }}>Read full book</button>}<button className="secondary-button" onClick={() => void createReadingSections()} disabled={loadingSections}>{loadingSections ? 'Creating…' : 'Create reading sections'}</button><button className="text-button" onClick={() => setAdjusting(true)}>Set chapters manually</button></div>
              {confirmingContinuous && <div className="continuous-confirmation" role="group" aria-label="Confirm continuous reading replacement"><p><strong>Replace the saved chapter structure with one Full book section?</strong> The PDF, extracted text, and your saved reading position will be kept.</p><div>
                  <button className="text-button" onClick={() => { setConfirmingContinuous(false); setContinuousFailed(false) }} disabled={switchingContinuous}>Keep saved contents</button>
                  <button className="primary" onClick={() => void confirmContinuousReading()} disabled={switchingContinuous}>{switchingContinuous ? 'Replacing…' : continuousFailed ? 'Try again' : 'Replace with continuous reading'}</button>
                </div></div>}
            </div>}
            {!loadingCandidates && !candidateLoadFailed && !noReliableDetectedChapters && draftMode !== 'redetect' && sortedBoundaries.length === 0 && <div className="notice"><strong>Couldn’t reliably detect chapters.</strong> The full book remains available for continuous reading. Choose Adjust chapters to set boundaries manually.</div>}

            <div className="compact-contents">
              {draftOpeningPages.length > 0 && <details className="matter-group"><summary>Opening pages <span>{draftOpeningPages.length}</span></summary><ol>{draftOpeningPages.map(draftEntry)}</ol></details>}
              {draftIntroductions.length > 0 && <ol className="contents-list introduction-list">{draftIntroductions.map(draftEntry)}</ol>}
              <div className="chapter-groups">{draftGroups.map((group, index) => <section className="contents-group" key={group.section?.startParagraphId ?? `${group.label ?? 'chapters'}-${index}`}>
                {group.label && <div className="contents-group-label"><span>{group.label}</span>{group.section && <button className="source-page" onClick={() => setPreviewPage(group.section!.startPage)} aria-label={`Preview ${group.label} in the original PDF on page ${group.section.startPage}`}>p. {group.section.startPage}</button>}</div>}
                {group.entries.length > 0 && <ol className="contents-list">{group.entries.map(draftEntry)}</ol>}
              </section>)}</div>
              {draftAdditionalMaterial.length > 0 && <details className="matter-group additional-material"><summary>Additional material <span>{draftAdditionalMaterial.length}</span></summary><ol>{draftAdditionalMaterial.map(draftEntry)}</ol></details>}
            </div>
          </section> : <>
          <div className="advanced-editor-heading"><div><h3>Adjust chapters</h3><p>Candidate evidence and manual boundary tools edit the same unsaved proposal.</p></div><button className="secondary-button" onClick={() => setAdjusting(false)}>Review included chapters</button></div>

          <div className="candidate-heading"><h3>Proposed contents</h3><span>{loadingCandidates ? 'Detecting…' : `${candidates.length} candidates`}</span></div>
          {!loadingCandidates && candidates.length === 0 && <div className="notice">No structural suggestions were found. Use the page/search fallback below.</div>}
          <div className="candidate-list">{candidates.map(candidate => {
            const selected = boundaries.some(item => item.startParagraphId === candidate.startParagraphId)
            return <article className={selected ? 'candidate-card selected' : 'candidate-card'} key={candidate.startParagraphId} style={{ '--candidate-depth': Math.min(candidate.hierarchyLevel, 4) } as React.CSSProperties}>
              <button className="candidate-select" onClick={() => toggleCandidate(candidate)} aria-pressed={selected}><span className="candidate-check">{selected ? '✓' : '+'}</span><span><small>{candidate.source} · PDF p. {candidate.startPage} · level {candidate.hierarchyLevel + 1}</small><strong>{candidate.title}</strong><em>{kindLabels[candidate.suggestedKind]} · {candidate.confidence} confidence</em></span></button>
              <div className="candidate-evidence"><p>{candidate.reason}</p><div className="candidate-previews"><p><b>Opens</b>{candidate.openingPreview}</p><p><b>Ends near</b>{candidate.endingPreview}</p></div></div>
              <button className="link-button" onClick={() => setPreviewPage(candidate.startPage)}>Preview page</button>
            </article>
          })}</div>

          {sortedBoundaries.length > 0 && <div className="boundary-names"><h3>Included contents</h3>{sortedBoundaries.map(boundary => <div className="selected-boundary" key={boundary.startParagraphId}>
            <button className="selected-page" onClick={() => setPreviewPage(boundary.startPage)}>p. {boundary.startPage}</button>
            <label className="field"><span>Title</span><input value={boundary.title} maxLength={300} onChange={event => updateBoundary(boundary.startParagraphId, { title: event.target.value })} /></label>
            <label className="field"><span>Classification</span><select value={boundary.kind} onChange={event => updateBoundary(boundary.startParagraphId, { kind: event.target.value as ReadingSectionKind })}>{Object.entries(kindLabels).map(([value, label]) => <option value={value} key={value}>{label}</option>)}</select></label>
            <button className="text-button" onClick={() => setBoundaries(items => items.filter(item => item.startParagraphId !== boundary.startParagraphId))}>Exclude</button>
          </div>)}</div>}

          <section className="manual-fallback">
            <button className="manual-toggle" onClick={() => setManualOpen(value => !value)} aria-expanded={manualOpen}><span>Move or add a boundary manually</span><span>{manualOpen ? '−' : '+'}</span></button>
            {manualOpen && <div className="manual-panel">
              <p>Jump to a PDF page or search extracted text. Add the correct paragraph, then exclude the old boundary. Results are paged so the full book is never rendered at once.</p>
              <form className="manual-search" onSubmit={event => { event.preventDefault(); void searchParagraphs(1) }}>
                <label className="field"><span>Text search</span><input value={query} onChange={event => setQuery(event.target.value)} placeholder="Heading or phrase" /></label>
                <label className="field"><span>PDF page</span><input type="number" min="1" max={book.pageCount} value={pdfPage} onChange={event => setPdfPage(event.target.value)} placeholder={`1–${book.pageCount}`} /></label>
                <button className="secondary-button">Find paragraphs</button>
              </form>
              {paragraphs && <><div className="manual-result-summary"><span>{paragraphs.total} matching paragraphs</span><span>PDF pages {paragraphs.firstPdfPage}–{paragraphs.lastPdfPage}</span></div>
                <div className="paragraph-picker">{paragraphs.items.map(paragraph => { const selected = boundaries.some(x => x.startParagraphId === paragraph.id); return <div className={selected ? 'boundary-row selected' : 'boundary-row'} key={paragraph.id}>
                  <button className="boundary-control" onClick={() => addManual(paragraph)} disabled={selected}>{selected ? 'Included' : '+ Start here'}</button><button className="page-label" onClick={() => setPreviewPage(paragraph.pageNumber)}>p. {paragraph.pageNumber}</button><span>{paragraph.text}</span>
                </div> })}</div>
                <div className="result-pages"><button disabled={resultPage <= 1} onClick={() => void searchParagraphs(resultPage - 1)}>← Previous</button><span>Page {resultPage} of {Math.max(1, Math.ceil(paragraphs.total / paragraphs.pageSize))}</span><button disabled={resultPage * paragraphs.pageSize >= paragraphs.total} onClick={() => void searchParagraphs(resultPage + 1)}>Next →</button></div></>}
            </div>}
          </section>
          <div className="advanced-return"><span>Adjustments remain part of this unsaved proposal.</span><button className="secondary-button" onClick={() => setAdjusting(false)}>Review included chapters</button></div>
          </>}
        </div>}
      </section>
    </main>
    {previewPage !== null && <Suspense fallback={null}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}
  </div>
}
