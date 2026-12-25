import { lazy, Suspense, useEffect, useMemo, useRef, useState } from 'react'
import { ApiError, deleteVocabularyNote, getBook, getVocabularyNotes, getVocabularyPractice, getVocabularyPracticeEligibility, replaceVocabularyPractice, retryVocabularyQuiz, retryVocabularyQuizSave, retryVocabularyWrittenBatchSave, retryVocabularyWrittenSave, skipVocabularyWritten, startVocabularyPractice, startVocabularyWritten, submitVocabularyRecognition, submitVocabularyWritten, submitVocabularyWrittenBatch } from '../api'
import type { BookDetail, VocabularyNote, VocabularyPracticeItem, VocabularyPracticeSession, VocabularyWrittenAttempt } from '../types'
import { nextUnanswered, practiceCounts } from '../vocabularyPracticeState'
import { completeWrittenDraft as completeDraft, readWrittenDraft as readDraft, saveWrittenDraft, writtenDraftStorageKey } from '../writtenPracticeDrafts'
import { WrittenFeedback } from './WrittenFeedback'
import { WrittenPracticeResults } from './WrittenPracticeResults'
import { migrateLegacyBookDeviceState } from '../auth'
import { allVocabularyScope, notesInVocabularyScope, vocabularyScopeError, vocabularyScopeRequest, type VocabularyScopeSelection } from '../vocabularyScope'
import { VocabularyScopeControls } from './VocabularyScopeControls'

const PdfPreview = lazy(() => import('./PdfPreview'))
interface Props { accountId: string; bookId: string; onBack: () => void; onBooks: () => void }
type PracticeView = 'notes' | 'setup' | 'exercise' | 'written' | 'results'

const selectedWritten = (session: VocabularyPracticeSession) => session.items.filter(item => item.writtenOrder !== null).sort((a, b) => (a.writtenOrder ?? 0) - (b.writtenOrder ?? 0))
const latestAttempt = (item: VocabularyPracticeItem) => item.writtenAttempts.at(-1)
const writtenFinished = (item: VocabularyPracticeItem) => item.writtenSkipped || item.writtenAttempts.some(attempt => attempt.status === 'ready')
const practiceStorageKey = (accountId: string, bookId: string) => `margin:vocabulary-practice:${accountId}:${bookId}`
const pendingPracticeStorageKey = (accountId: string, bookId: string) => `margin:vocabulary-practice-pending:${accountId}:${bookId}`
const viewForSession = (session: VocabularyPracticeSession): PracticeView => session.mode === 'written'
  ? session.status === 'completed' ? 'results' : 'written'
  : session.mode === 'quickQuiz'
    ? session.status === 'completed' ? 'results' : 'exercise'
    : nextUnanswered(session.items) ? 'exercise' : session.status === 'completed' ? 'results' : session.writtenStartedAt ? 'written' : 'results'

export function VocabularyNotes({ accountId, bookId, onBack, onBooks }: Props) {
  const readWrittenDraft = (sessionId: string, itemId: string) => readDraft(localStorage, accountId, bookId, sessionId, itemId)
  const savedPracticeKey = practiceStorageKey(accountId, bookId)
  const [book, setBook] = useState<BookDetail>()
  const [notes, setNotes] = useState<VocabularyNote[]>([])
  const [loadAttempt, setLoadAttempt] = useState(0)
  const [view, setView] = useState<PracticeView>('notes')
  const [error, setError] = useState('')
  const [removing, setRemoving] = useState<string>()
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [practice, setPractice] = useState<VocabularyPracticeSession>()
  const [practiceLoading, setPracticeLoading] = useState(false)
  const [resumeUnavailable, setResumeUnavailable] = useState(false)
  const [resumeAttempt, setResumeAttempt] = useState(0)
  const [practiceScope, setPracticeScope] = useState<VocabularyScopeSelection>(allVocabularyScope)
  const [eligiblePracticeCount, setEligiblePracticeCount] = useState<number>()
  const [eligibilityLoading, setEligibilityLoading] = useState(false)
  const [eligibilityError, setEligibilityError] = useState('')
  const [practiceMode, setPracticeMode] = useState<'written' | 'quickQuiz'>('written')
  const [practiceCount, setPracticeCount] = useState<3 | 5 | 10 | 15>(3)
  const [practiceBusy, setPracticeBusy] = useState(false)
  const [startingNewPractice, setStartingNewPractice] = useState(false)
  const [confirmReplacement, setConfirmReplacement] = useState(false)
  const [answer, setAnswer] = useState('')
  const [reviewingItemId, setReviewingItemId] = useState<string>()
  const [writtenMeaning, setWrittenMeaning] = useState('')
  const [writtenSentence, setWrittenSentence] = useState('')
  const [writtenDraftState, setWrittenDraftState] = useState<'saved' | 'error'>('saved')
  const [reviewingWrittenItemId, setReviewingWrittenItemId] = useState<string>()
  const [revisingWrittenItemId, setRevisingWrittenItemId] = useState<string>()
  const [writtenIndex, setWrittenIndex] = useState(0)
  const [writtenOverview, setWrittenOverview] = useState(false)
  const [writtenDraftVersion, setWrittenDraftVersion] = useState(0)
  const [noteSearch, setNoteSearch] = useState('')
  const [noteScope, setNoteScope] = useState<VocabularyScopeSelection>(allVocabularyScope)
  const [expandedNotes, setExpandedNotes] = useState<Set<string>>(() => new Set())
  const transitionHeading = useRef<HTMLHeadingElement>(null)
  const resultsScrollPosition = useRef(0)
  const restoreResultsScroll = useRef(false)
  const actionInFlight = useRef(false)
  const startRequestId = useRef<string | undefined>(undefined)
  const submissionIds = useRef(new Map<string, string>())
  const writtenSubmissionIds = useRef(new Map<string, string>())
  const writtenBatchId = useRef<string | undefined>(undefined)
  const pendingPracticeKey = pendingPracticeStorageKey(accountId, bookId)

  useEffect(() => {
    let active = true
    Promise.all([getBook(bookId), getVocabularyNotes(bookId)]).then(([nextBook, nextNotes]) => {
      if (active) {
        migrateLegacyBookDeviceState(accountId, bookId)
        setBook(nextBook); setNotes(nextNotes)
      }
    }).catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'Could not load vocabulary notes.') })
    return () => { active = false }
  }, [accountId, bookId, loadAttempt])

  useEffect(() => {
    if (!book) return
    const savedSessionId = localStorage.getItem(savedPracticeKey)
    const pendingSessionId = localStorage.getItem(pendingPracticeKey)
    const sessionId = pendingSessionId ?? savedSessionId
    if (!sessionId) return
    let active = true
    setPracticeLoading(true)
    const applySession = (value: VocabularyPracticeSession) => {
      if (!active) return
      if (value.status === 'abandoned') {
        localStorage.removeItem(savedPracticeKey)
        localStorage.removeItem(pendingPracticeKey)
        setPractice(undefined)
        setView('notes')
        return
      }
      setPractice(value)
      setResumeUnavailable(false)
      localStorage.setItem(savedPracticeKey, value.id)
      localStorage.removeItem(pendingPracticeKey)
      setReviewingItemId(undefined)
      setView('notes')
    }
    const openSavedPractice = async () => {
      try { applySession(await getVocabularyPractice(bookId, sessionId)) }
      catch (reason) {
        if (reason instanceof ApiError && reason.status === 404 && pendingSessionId) {
          localStorage.removeItem(pendingPracticeKey)
          if (savedSessionId) {
            try { applySession(await getVocabularyPractice(bookId, savedSessionId)); return }
            catch (savedReason) { reason = savedReason }
          }
        }
        if (reason instanceof ApiError && reason.status === 404) {
          localStorage.removeItem(savedPracticeKey)
          setResumeUnavailable(false)
        } else setResumeUnavailable(true)
        if (active) setError(reason instanceof ApiError && reason.status === 404
          ? 'That saved practice session is no longer available. You can start a new one.'
          : 'Margin could not reach your saved practice session. Your resume reference is safe; check your connection and try again.')
      }
      finally { if (active) setPracticeLoading(false) }
    }
    void openSavedPractice()
    return () => { active = false }
  }, [book?.id, bookId, pendingPracticeKey, resumeAttempt, savedPracticeKey])

  const writtenItems = practice ? selectedWritten(practice) : []
  const currentWrittenItem = practice && practice.writtenStartedAt
    ? (revisingWrittenItemId ? practice.items.find(item => item.id === revisingWrittenItemId) : writtenOverview ? undefined : writtenItems[writtenIndex])
    : undefined
  const writtenDraftKey = currentWrittenItem && practice ? writtenDraftStorageKey(accountId, bookId, practice.id, currentWrittenItem.id) : undefined

  useEffect(() => {
    if (!writtenDraftKey || !currentWrittenItem) return
    const draft = practice ? readWrittenDraft(practice.id, currentWrittenItem.id) : undefined
    if (draft) { setWrittenMeaning(draft.meaning ?? ''); setWrittenSentence(draft.sentence ?? ''); return }
    const prior = revisingWrittenItemId ? latestAttempt(currentWrittenItem) : undefined
    setWrittenMeaning(prior?.meaningAnswer ?? ''); setWrittenSentence(prior?.sentenceAnswer ?? '')
  }, [writtenDraftKey, currentWrittenItem?.id, revisingWrittenItemId])

  useEffect(() => {
    if (!writtenDraftKey || view !== 'written' || reviewingWrittenItemId) return
    try {
      saveWrittenDraft(localStorage, accountId, bookId, practice!.id, currentWrittenItem!.id, { meaning: writtenMeaning, sentence: writtenSentence, updatedAt: new Date().toISOString() })
      setWrittenDraftState('saved')
    } catch { setWrittenDraftState('error') }
  }, [writtenDraftKey, writtenMeaning, writtenSentence, view, reviewingWrittenItemId])

  useEffect(() => {
    if (!practice?.writtenStartedAt || revisingWrittenItemId || reviewingWrittenItemId) return
    const items = selectedWritten(practice)
    const firstIncomplete = items.findIndex(item => !item.writtenSkipped && !item.writtenAttempts.some(attempt => attempt.status === 'ready')
      && !completeDraft(readWrittenDraft(practice.id, item.id)))
    if (firstIncomplete >= 0) { setWrittenIndex(firstIncomplete); setWrittenOverview(false) }
    else if (items.length > 0) setWrittenOverview(true)
  }, [practice?.id, practice?.writtenStartedAt])

  useEffect(() => {
    if (view !== 'notes') {
      const top = view === 'results' && restoreResultsScroll.current ? resultsScrollPosition.current : 0
      restoreResultsScroll.current = false
      window.scrollTo({ top })
      requestAnimationFrame(() => transitionHeading.current?.focus({ preventScroll: true }))
    }
  }, [view, reviewingItemId, reviewingWrittenItemId])

  const groups = useMemo(() => {
    const map = new Map<string, { key: string; title: string; order: number; notes: VocabularyNote[] }>()
    for (const note of notes) {
      const key = note.sectionId ?? `${note.sectionOrder}:${note.sectionTitle}`
      const group = map.get(key) ?? { key, title: note.sectionTitle, order: note.sectionOrder, notes: [] }
      group.notes.push(note); map.set(key, group)
    }
    return [...map.values()].sort((a, b) => a.order - b.order)
  }, [notes])

  const scopedNotes = useMemo(() => book ? notesInVocabularyScope(notes, book, noteScope) : [], [book, notes, noteScope])
  const filteredGroups = useMemo(() => {
    const query = noteSearch.trim().toLocaleLowerCase()
    const scopedIds = new Set(scopedNotes.map(note => note.id))
    return groups.map(group => ({
      ...group,
      notes: group.notes.filter(note => scopedIds.has(note.id) && (!query || note.selectedText.toLocaleLowerCase().includes(query))),
    })).filter(group => group.notes.length > 0)
  }, [groups, noteSearch, scopedNotes])
  const matchingNoteCount = filteredGroups.reduce((total, group) => total + group.notes.length, 0)
  const practiceScopeValidation = book ? vocabularyScopeError(book, practiceScope) : undefined
  const actualPracticeCount = Math.min(practiceCount, eligiblePracticeCount ?? 0)

  useEffect(() => {
    if (!book || view !== 'setup') return
    if (practiceScopeValidation) {
      setEligiblePracticeCount(undefined); setEligibilityError(practiceScopeValidation); setEligibilityLoading(false); return
    }
    let active = true
    setEligibilityLoading(true); setEligibilityError('')
    getVocabularyPracticeEligibility(bookId, vocabularyScopeRequest(practiceScope)).then(result => {
      if (active) setEligiblePracticeCount(result.eligibleCount)
    }).catch(reason => {
      if (active) {
        setEligiblePracticeCount(undefined)
        setEligibilityError(reason instanceof ApiError && reason.status === 400
          ? reason.message
          : 'Margin could not check this scope. Your selection is still here.')
      }
    }).finally(() => { if (active) setEligibilityLoading(false) })
    return () => { active = false }
  }, [book, bookId, practiceScope, practiceScopeValidation, view])

  const toggleNote = (noteId: string) => setExpandedNotes(current => {
    const next = new Set(current)
    if (next.has(noteId)) next.delete(noteId); else next.add(noteId)
    return next
  })

  const remove = async (note: VocabularyNote) => {
    setRemoving(note.id); setError('')
    try {
      await deleteVocabularyNote(bookId, note.id)
      setNotes(current => current.filter(item => item.id !== note.id))
      setExpandedNotes(current => { const next = new Set(current); next.delete(note.id); return next })
    }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not remove this note.') }
    finally { setRemoving(undefined) }
  }

  const openPractice = () => {
    setError('')
    if (!practice) { setView('setup'); return }
    setView(reviewingItemId ? 'exercise' : reviewingWrittenItemId ? 'written' : viewForSession(practice))
  }

  const openNewPractice = () => {
    setError(''); setConfirmReplacement(false); setStartingNewPractice(Boolean(practice)); startRequestId.current = undefined
    setView('setup')
  }

  const cancelSetup = () => {
    setError(''); setConfirmReplacement(false); setStartingNewPractice(false); startRequestId.current = undefined
    setView('notes')
  }

  const startPractice = async (replacementConfirmed = false) => {
    const replacesUnfinished = startingNewPractice && practice && practice.status !== 'completed'
    if (replacesUnfinished && !replacementConfirmed) { setConfirmReplacement(true); setError(''); return }
    if (actionInFlight.current || practiceScopeValidation || eligibilityLoading || eligiblePracticeCount === undefined || eligiblePracticeCount === 0) return
    actionInFlight.current = true
    setPracticeBusy(true); setError('')
    try {
      const requestId = startRequestId.current ?? crypto.randomUUID()
      startRequestId.current = requestId
      localStorage.setItem(pendingPracticeKey, requestId)
      const scope = vocabularyScopeRequest(practiceScope)
      const session = replacesUnfinished
        ? await replaceVocabularyPractice(bookId, practice.id, scope, practiceCount, requestId, practiceMode)
        : await startVocabularyPractice(bookId, scope, practiceCount, requestId, practiceMode)
      setPractice(session); setView(viewForSession(session)); setAnswer(''); setReviewingItemId(undefined); startRequestId.current = undefined
      setStartingNewPractice(false); setConfirmReplacement(false)
      localStorage.setItem(savedPracticeKey, session.id)
      localStorage.removeItem(pendingPracticeKey)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not start practice.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const currentItem = practice ? nextUnanswered(practice.items) : undefined
  const reviewingItem = practice?.items.find(item => item.id === reviewingItemId && item.answered)
  const counts = practiceCounts(practice?.items ?? [])
  const answeredCount = (practice?.items.length ?? 0) - counts.unassessed
  const activeItem = reviewingItem ?? currentItem
  const questionNumber = activeItem ? activeItem.order + 1 : Math.max(answeredCount, 1)
  const writtenReviewItem = practice?.items.find(item => item.id === reviewingWrittenItemId)
  const writtenReviewAttempt = writtenReviewItem ? latestAttempt(writtenReviewItem) : undefined
  const readyWrittenFeedback = writtenItems.filter(item => {
    const attempt = latestAttempt(item)
    return attempt?.status === 'ready' || attempt?.status === 'couldntSave'
  })
  const writtenReviewIndex = readyWrittenFeedback.findIndex(item => item.id === reviewingWrittenItemId)
  const writtenNumber = (writtenReviewItem ?? currentWrittenItem)?.writtenOrder ?? Math.max(writtenItems.length - 1, 0)
  const overviewDrafts = practice ? writtenItems.map(item => ({ item, draft: readWrittenDraft(practice.id, item.id) })) : []
  void writtenDraftVersion
  const writtenAnsweredCount = overviewDrafts.filter(({ draft }) => completeDraft(draft)).length
  const writtenSkippedCount = overviewDrafts.filter(({ item, draft }) => item.writtenSkipped && !completeDraft(draft)).length

  const submit = async (notSure = false, choice?: string) => {
    if (!practice || !currentItem || actionInFlight.current) return
    actionInFlight.current = true
    setPracticeBusy(true); setError('')
    try {
      const submissionId = submissionIds.current.get(currentItem.id) ?? crypto.randomUUID()
      submissionIds.current.set(currentItem.id, submissionId)
      const next = await submitVocabularyRecognition(bookId, practice.id, currentItem.id, choice ?? (answer || undefined), notSure, submissionId)
      setPractice(next); setAnswer(''); setReviewingItemId(currentItem.id); submissionIds.current.delete(currentItem.id)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save that answer. Try again.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const reloadPractice = async () => {
    if (!practice || actionInFlight.current) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try { const next = await getVocabularyPractice(bookId, practice.id); setPractice(next); setReviewingItemId(undefined); setReviewingWrittenItemId(undefined); setView(viewForSession(next)) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not reload this practice session.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const retryQuiz = async (saveOnly = false) => {
    if (!practice || actionInFlight.current) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const next = saveOnly && practice.quizRecoveryToken
        ? await retryVocabularyQuizSave(bookId, practice.quizRecoveryToken)
        : await retryVocabularyQuiz(bookId, practice.id)
      setPractice(next); setReviewingItemId(undefined); setView(viewForSession(next))
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not prepare this quick quiz. Try again explicitly.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const exitPractice = () => { setView('notes'); setError('') }
  const finishPractice = () => {
    setPractice(undefined); setReviewingItemId(undefined); setView('notes')
    localStorage.removeItem(savedPracticeKey)
    localStorage.removeItem(pendingPracticeKey)
  }

  const beginWritten = async () => {
    if (!practice || actionInFlight.current) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const next = await startVocabularyWritten(bookId, practice.id, crypto.randomUUID())
      setPractice(next); setReviewingWrittenItemId(undefined); setRevisingWrittenItemId(undefined); setWrittenIndex(0); setWrittenOverview(false); setView('written')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not start written practice.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const submitWritten = async () => {
    if (!practice || !currentWrittenItem || !revisingWrittenItemId || actionInFlight.current || !writtenMeaning.trim() || !writtenSentence.trim()) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const key = `${currentWrittenItem.id}:${writtenMeaning}:${writtenSentence}`
      const submissionId = writtenSubmissionIds.current.get(key) ?? crypto.randomUUID()
      writtenSubmissionIds.current.set(key, submissionId)
      const next = await submitVocabularyWritten(bookId, practice.id, currentWrittenItem.id, writtenMeaning, writtenSentence, submissionId)
      setPractice(next)
      const updated = next.items.find(item => item.id === currentWrittenItem.id)
      const attempt = updated ? latestAttempt(updated) : undefined
      if (attempt?.status === 'ready' || attempt?.status === 'couldntSave') {
        setReviewingWrittenItemId(currentWrittenItem.id); setRevisingWrittenItemId(undefined)
        if (attempt.status === 'ready' && writtenDraftKey) localStorage.removeItem(writtenDraftKey)
      }
      if (attempt?.status === 'failed') setError(attempt.errorMessage ?? 'Could not assess this response. Your writing is saved; try again explicitly.')
      if (attempt?.status !== 'failed') writtenSubmissionIds.current.delete(key)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not assess that response. Your device draft is still saved.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const nextWrittenDraft = () => {
    if (!practice || !currentWrittenItem || !writtenMeaning.trim() || !writtenSentence.trim()) return
    if (writtenDraftKey) {
      saveWrittenDraft(localStorage, accountId, bookId, practice.id, currentWrittenItem.id, { meaning: writtenMeaning, sentence: writtenSentence, updatedAt: new Date().toISOString() })
      setWrittenDraftVersion(value => value + 1)
    }
    setWrittenMeaning(''); setWrittenSentence('')
    if (writtenIndex + 1 >= writtenItems.length) setWrittenOverview(true)
    else setWrittenIndex(value => value + 1)
  }

  const editWrittenDraft = (itemId: string) => {
    const index = writtenItems.findIndex(item => item.id === itemId)
    if (index < 0) return
    setWrittenIndex(index); setWrittenOverview(false); setReviewingWrittenItemId(undefined); setRevisingWrittenItemId(undefined)
  }

  const submitWrittenBatch = async (saveOnly = false) => {
    if (!practice || actionInFlight.current) return
    if (saveOnly) {
      if (!practice.writtenBatchRecoveryToken) return
      actionInFlight.current = true; setPracticeBusy(true); setError('')
      try {
        const next = await retryVocabularyWrittenBatchSave(bookId, practice.writtenBatchRecoveryToken)
        setPractice(next); setWrittenOverview(false)
        for (const item of selectedWritten(next).filter(value => value.writtenAttempts.some(attempt => attempt.status === 'ready')))
          localStorage.removeItem(writtenDraftStorageKey(accountId, bookId, next.id, item.id))
        const first = selectedWritten(next).find(item => item.writtenAttempts.some(attempt => attempt.status === 'ready'))
        setReviewingWrittenItemId(first?.id)
      } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save the reviewed responses. Try again.') }
      finally { actionInFlight.current = false; setPracticeBusy(false) }
      return
    }
    const responses = overviewDrafts.filter(({ draft }) => completeDraft(draft)).map(({ item, draft }) => {
      const key = `batch:${item.id}:${draft!.meaning}:${draft!.sentence}`
      const submissionId = writtenSubmissionIds.current.get(key) ?? crypto.randomUUID()
      writtenSubmissionIds.current.set(key, submissionId)
      return { itemId: item.id, submissionId, meaning: draft!.meaning, sentence: draft!.sentence }
    })
    if (responses.length === 0) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const batchId = writtenBatchId.current ?? crypto.randomUUID()
      writtenBatchId.current = batchId
      const next = await submitVocabularyWrittenBatch(bookId, practice.id, batchId, responses)
      setPractice(next)
      if (next.writtenBatchStatus === 'failed') {
        setError(next.writtenBatchError ?? 'Margin could not review these responses. Your writing is saved; retry explicitly.')
        writtenBatchId.current = undefined; writtenSubmissionIds.current.clear(); return
      }
      if (next.writtenBatchStatus === 'pending') {
        setError('This review is already being processed. Your drafts remain saved.')
        return
      }
      if (next.writtenBatchStatus === 'couldntSave') return
      for (const response of responses) localStorage.removeItem(writtenDraftStorageKey(accountId, bookId, practice.id, response.itemId))
      writtenBatchId.current = undefined; writtenSubmissionIds.current.clear(); setWrittenOverview(false)
      const first = selectedWritten(next).find(item => responses.some(response => response.itemId === item.id))
      setReviewingWrittenItemId(first?.id)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not review these responses. Your drafts remain saved.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const skipWritten = async () => {
    if (!practice || !currentWrittenItem || actionInFlight.current) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const next = await skipVocabularyWritten(bookId, practice.id, currentWrittenItem.id, crypto.randomUUID())
      if (writtenDraftKey) localStorage.removeItem(writtenDraftKey)
      setPractice(next); setWrittenMeaning(''); setWrittenSentence(''); setRevisingWrittenItemId(undefined)
      setWrittenDraftVersion(value => value + 1)
      if (writtenIndex + 1 >= writtenItems.length) setWrittenOverview(true)
      else setWrittenIndex(value => value + 1)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not skip this word.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const retryWrittenSave = async (attempt: VocabularyWrittenAttempt) => {
    if (!practice || !attempt.recoveryToken || actionInFlight.current) return
    actionInFlight.current = true; setPracticeBusy(true); setError('')
    try {
      const next = await retryVocabularyWrittenSave(bookId, attempt.recoveryToken)
      setPractice(next); setReviewingWrittenItemId(reviewingWrittenItemId)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save the feedback. Try again.') }
    finally { actionInFlight.current = false; setPracticeBusy(false) }
  }

  const openWrittenReview = (itemId: string) => {
    resultsScrollPosition.current = window.scrollY
    setWrittenOverview(false); setRevisingWrittenItemId(undefined); setReviewingWrittenItemId(itemId); setView('written')
  }

  const returnToWrittenResults = () => {
    restoreResultsScroll.current = true
    setWrittenMeaning(''); setWrittenSentence(''); setReviewingWrittenItemId(undefined); setView('results')
  }

  const moveWrittenReview = (offset: number) => {
    const item = readyWrittenFeedback[writtenReviewIndex + offset]
    if (item) setReviewingWrittenItemId(item.id)
  }

  if (!book) return <div className="shell vocabulary-notes-screen">
    <header className="sub-header overview-header"><button className="back" onClick={onBooks}>← My books</button><span className="wordmark">Margin</span><span aria-hidden="true" /></header>
    <main className="center-state">
      <p role={error ? 'alert' : 'status'}>{error || 'Opening vocabulary notes…'}</p>
      {error && <div className="practice-actions"><button className="primary" onClick={() => { setError(''); setLoadAttempt(value => value + 1) }}>Try again</button><button className="text-button" onClick={onBooks}>My books</button></div>}
    </main>
  </div>

  const practiceHeader = (view === 'exercise' || (view === 'written' && !reviewingWrittenItemId)) && practice ? <>
    <div className="practice-topline">
      <button className="text-button practice-exit" onClick={exitPractice}>← Exit practice</button>
      <span>{view === 'written' ? `Written ${writtenNumber + 1} of ${writtenItems.length}` : `Question ${questionNumber} of ${practice.items.length}`}</span>
    </div>
    <div className="practice-progress" role="progressbar" aria-label="Practice progress" aria-valuemin={0} aria-valuemax={view === 'written' ? writtenItems.length : practice.items.length} aria-valuenow={view === 'written' ? writtenItems.filter(writtenFinished).length : answeredCount}>
      <span style={{ width: `${view === 'written' ? (writtenItems.length ? writtenItems.filter(writtenFinished).length / writtenItems.length * 100 : 0) : (practice.items.length ? answeredCount / practice.items.length * 100 : 0)}%` }} />
    </div>
  </> : null

  return <div className="shell vocabulary-notes-screen">
    <header className="sub-header overview-header"><button className="back" onClick={onBack}>← Back</button><span className="wordmark">Margin</span><span aria-hidden="true" /></header>
    {view === 'notes' && <main className="vocabulary-notes-page">
      <div className="notes-heading"><p className="eyebrow">{book.title}</p><div className="notes-title-row"><div><h1>Vocabulary notes</h1><p>Only expressions you explicitly asked Margin to explain appear here. Grouping follows the book’s current contents.</p></div>{(practice || notes.length > 0) && <div className="practice-entry-actions">{practice
        ? <><button className="primary" onClick={openPractice} disabled={practiceLoading}>{practiceLoading ? 'Opening…' : practice.status === 'completed' ? 'View results' : 'Resume practice'}</button>{notes.length > 0 && <button className="secondary-button" onClick={openNewPractice} disabled={practiceLoading}>Start new practice</button>}</>
        : <button className="primary" onClick={openNewPractice} disabled={practiceLoading}>{practiceLoading ? 'Opening…' : 'Start practice'}</button>}</div>}</div></div>
      {error && <p className="inline-error" role="alert">{error}</p>}
      {resumeUnavailable && <div className="scope-status is-error" role="alert"><strong>Saved practice is still available</strong><p>Margin could not reach it. Your resume reference and drafts have not been removed.</p><button className="secondary-button" disabled={practiceLoading} onClick={() => { setPracticeLoading(true); setError(''); setResumeAttempt(value => value + 1) }}>{practiceLoading ? 'Checking…' : 'Check saved practice'}</button></div>}
      {notes.length === 0 && <div className="empty-notes"><h2>No saved vocabulary yet</h2><p>Select a word or short phrase while reading, then choose Explain.</p></div>}
      {notes.length > 0 && <div className="notes-tools">
        <label className="notes-search">Search saved words<input type="search" value={noteSearch} onChange={event => setNoteSearch(event.target.value)} placeholder="Search words or phrases" /></label>
        <VocabularyScopeControls book={book} idPrefix="notes-scope" value={noteScope} onChange={setNoteScope} legend="Show notes from" />
        {vocabularyScopeError(book, noteScope) && <p className="scope-validation" role="alert">{vocabularyScopeError(book, noteScope)}</p>}
        <p className="notes-match-count" aria-live="polite"><strong>{matchingNoteCount}</strong> matching saved {matchingNoteCount === 1 ? 'word' : 'words'}</p>
      </div>}
      {notes.length > 0 && matchingNoteCount === 0 && <div className="empty-notes notes-no-results"><h2>No matching vocabulary</h2><p>No saved words match this search and scope. Margin will not include words from another section.</p><button className="text-button" onClick={() => { setNoteSearch(''); setNoteScope(allVocabularyScope()) }}>Clear search and scope</button></div>}
      {filteredGroups.map(group => <section className="notes-group" key={group.key}>
        <h2>{group.title}</h2>
        <div className="note-list">{group.notes.map(note => {
          const isExpanded = expandedNotes.has(note.id)
          const detailsId = `vocabulary-note-${note.id}`
          return <article className={`vocabulary-note${isExpanded ? ' is-expanded' : ''}`} key={note.id}>
          <button className="note-toggle" aria-expanded={isExpanded} aria-controls={detailsId} onClick={() => toggleNote(note.id)}>
            <span className="note-word">{note.selectedText}</span>
            <span className="note-meaning">{note.contextualMeaning}</span>
            <span className="note-page">PDF p. {note.sourcePage}</span>
            <span className="note-toggle-label">{isExpanded ? 'Hide details' : 'Show details'} <span aria-hidden="true">⌄</span></span>
          </button>
          {isExpanded && <div className="note-details" id={detailsId}>
            <blockquote>{note.originalSentence}</blockquote>
            <div className="note-explanation"><strong>In plain English</strong><p>{note.plainEnglishExplanation}</p></div>
            <div className="note-examples"><strong>Examples</strong><ol>{note.examples.map((example, index) => <li key={`${index}-${example}`}>{example}</li>)}</ol></div>
            <div className="note-detail-actions"><button className="source-page" onClick={() => setPreviewPage(note.sourcePage)}>Open source · PDF p. {note.sourcePage}</button><button className="remove-note" disabled={removing === note.id} onClick={() => void remove(note)}>{removing === note.id ? 'Removing…' : 'Remove note'}</button></div>
          </div>}
        </article>})}</div>
      </section>)}
    </main>}

    {view === 'setup' && <main className="practice-page practice-setup-view">
      <section className="practice-setup" aria-labelledby="practice-setup-title">
        <div><p className="eyebrow">Optional practice</p><h1 id="practice-setup-title" ref={transitionHeading} tabIndex={-1}>Choose what to practise</h1><p>Margin uses only explanations you explicitly saved. If there are fewer saved words in your choice, your session will be shorter.</p></div>
        {error && <p className="inline-error" role="alert">{error}</p>}
        <VocabularyScopeControls book={book} idPrefix="practice-scope" value={practiceScope} onChange={setPracticeScope} legend="Practise vocabulary from" />
        {eligibilityError && <div className="scope-status is-error" role="alert"><strong>Check this scope</strong><p>{eligibilityError}</p><button className="text-button" onClick={() => setPracticeScope(current => ({ ...current }))}>Check again</button></div>}
        <fieldset className="practice-mode-options"><legend>Practice mode</legend>
          <label><input type="radio" name="practice-mode" checked={practiceMode === 'written'} onChange={() => { setPracticeMode('written'); setPracticeCount(3) }} /><span><strong>Write and explain</strong><small>Explain each meaning in your own words and write an original sentence.</small></span></label>
          <label><input type="radio" name="practice-mode" checked={practiceMode === 'quickQuiz'} onChange={() => { setPracticeMode('quickQuiz'); setPracticeCount(10) }} /><span><strong>Quick quiz</strong><small>Choose the missing word or phrase from four answers.</small></span></label>
        </fieldset>
        <fieldset><legend>Number of words</legend>{practiceMode === 'written' ? <>
          <label><input type="radio" checked={practiceCount === 3} onChange={() => setPracticeCount(3)} /> 3 words</label><label><input type="radio" checked={practiceCount === 5} onChange={() => setPracticeCount(5)} /> 5 words</label><label><input type="radio" checked={practiceCount === 10} onChange={() => setPracticeCount(10)} /> 10 words</label>
        </> : <><label><input type="radio" checked={practiceCount === 10} onChange={() => setPracticeCount(10)} /> 10 words</label><label><input type="radio" checked={practiceCount === 15} onChange={() => setPracticeCount(15)} /> 15 words</label></>}</fieldset>
        {!eligibilityError && <div className="scope-status" role="status" aria-live="polite"><strong>{eligibilityLoading ? 'Checking saved vocabulary…' : eligiblePracticeCount === undefined ? 'Eligible vocabulary unavailable' : `${eligiblePracticeCount} eligible ${eligiblePracticeCount === 1 ? 'word/sense' : 'words/senses'}`}</strong>
          {!eligibilityLoading && eligiblePracticeCount !== undefined && <p>{eligiblePracticeCount === 0 ? 'Save vocabulary in this scope before starting practice.' : `This session will use ${actualPracticeCount}. It will not fill a shortfall from outside this scope.`}</p>}
        </div>}
        {confirmReplacement && practice && practice.status !== 'completed' && <div className="practice-replacement-confirmation" role="alert" aria-labelledby="replace-practice-title">
          <h2 id="replace-practice-title">Start a new practice session?</h2>
          <p>Starting will end your previous practice session. Its submitted answers and feedback will remain saved, but it will no longer be resumable.</p>
          <div className="practice-actions"><button className="text-button" disabled={practiceBusy} onClick={cancelSetup}>Cancel</button><button className="primary" disabled={practiceBusy || eligibilityLoading || eligiblePracticeCount === undefined || eligiblePracticeCount === 0 || Boolean(practiceScopeValidation)} onClick={() => void startPractice(true)}>{practiceBusy ? 'Starting…' : 'End previous and start'}</button></div>
        </div>}
        {!confirmReplacement && <div className="practice-actions"><button className="text-button" onClick={cancelSetup}>Cancel</button><button className="primary" disabled={practiceBusy || eligibilityLoading || eligiblePracticeCount === undefined || eligiblePracticeCount === 0 || Boolean(practiceScopeValidation)} onClick={() => void startPractice()}>{practiceBusy ? 'Preparing…' : 'Start practice'}</button></div>}
      </section>
    </main>}

    {view === 'exercise' && practice && <main className="practice-page practice-exercise-view">
      {practiceHeader}
      <section className="practice-content" aria-live="polite">
        {error && <p className="inline-error" role="alert">{error}</p>}
        {practice.mode === 'quickQuiz' && practice.quizGenerationStatus !== 'ready' ? <div className="practice-unavailable" role="alert">
          <h1 ref={transitionHeading} tabIndex={-1}>{practice.quizGenerationStatus === 'pending' ? 'Preparing your quick quiz' : practice.quizGenerationStatus === 'couldntSave' ? 'Questions couldn’t be saved' : 'Quick quiz isn’t ready'}</h1>
          <p>{practice.quizGenerationError ?? (practice.quizGenerationStatus === 'pending' ? 'Your session is saved. Check its status without starting another generation.' : 'Margin rejected or could not generate a reliable set of four-choice questions.')}</p>
          <div className="practice-actions">{practice.quizGenerationStatus === 'couldntSave' && practice.quizRecoveryToken
            ? <button className="primary" disabled={practiceBusy} onClick={() => void retryQuiz(true)}>{practiceBusy ? 'Saving…' : 'Retry saving'}</button>
            : (practice.quizGenerationStatus === 'failed' || practice.quizGenerationStatus === 'pending') && <button className="primary" disabled={practiceBusy} onClick={() => void retryQuiz()}>{practiceBusy ? 'Preparing…' : 'Retry generation'}</button>}
            <button className="secondary-button" disabled={practiceBusy} onClick={() => void reloadPractice()}>{practiceBusy ? 'Checking…' : 'Check saved session'}</button><button className="text-button" onClick={exitPractice}>Exit practice</button></div>
        </div> : reviewingItem ? <article className={`practice-feedback ${reviewingItem.correct ? 'is-correct' : 'needs-review'}`}>
          <p className="eyebrow">Question {reviewingItem.order + 1} feedback</p>
          <h1 ref={transitionHeading} tabIndex={-1}>{reviewingItem.correct ? 'Correct' : reviewingItem.skipped ? 'Not sure' : 'Not quite'}</h1>
          {!reviewingItem.skipped && <div className="feedback-row"><span>Your answer</span><strong>{reviewingItem.submittedAnswer}</strong></div>}
          <div className="feedback-row"><span>Correct answer</span><strong>{reviewingItem.selectedText}</strong></div>
          {reviewingItem.contextualMeaning && <div className="feedback-meaning"><span>In this context</span><p>{reviewingItem.contextualMeaning}</p></div>}
          <button className="source-page" onClick={() => setPreviewPage(reviewingItem.sourcePage)}>Source · PDF p. {reviewingItem.sourcePage}</button>
          <div className="practice-actions"><button className="primary" onClick={() => { setReviewingItemId(undefined); if (counts.unassessed === 0) setView('results') }}>{counts.unassessed > 0 ? 'Next question' : 'See results'}</button></div>
        </article> : currentItem && currentItem.questionSentence.trim() ? <form className="practice-question" onSubmit={event => { event.preventDefault(); if (currentItem.mode === 'typed' && answer.trim()) void submit() }}>
          <h1 ref={transitionHeading} tabIndex={-1} className="practice-prompt">Complete the sentence</h1>
          <blockquote>{currentItem.questionSentence}</blockquote>
          {currentItem.mode === 'choice' ? <div className="practice-choices">{currentItem.choices.map(choice => <button key={choice} type="button" className="secondary-button" disabled={practiceBusy} onClick={() => void submit(false, choice)}>{choice}</button>)}</div>
            : <label className="practice-typed">Missing word or phrase<input autoFocus value={answer} onChange={event => setAnswer(event.target.value)} disabled={practiceBusy} /></label>}
          <div className="practice-actions">{currentItem.mode === 'typed' && <button type="submit" className="primary" disabled={practiceBusy || !answer.trim()}>Check answer</button>}<button type="button" className="text-button" disabled={practiceBusy} onClick={() => void submit(true)}>Not sure</button></div>
        </form> : <div className="practice-unavailable" role="alert">
          <h1 ref={transitionHeading} tabIndex={-1}>This practice question isn’t available</h1><p>Your session is still saved. Reload it, or leave practice and try again later.</p><div className="practice-actions"><button className="primary" disabled={practiceBusy} onClick={() => void reloadPractice()}>{practiceBusy ? 'Reloading…' : 'Reload practice'}</button><button className="text-button" onClick={exitPractice}>Exit practice</button></div>
        </div>}
      </section>
    </main>}

    {view === 'written' && practice && <main className={`practice-page practice-written-view${reviewingWrittenItemId ? ' is-reviewing' : ''}`}>
      {practiceHeader}
      <section className="practice-content" aria-live="polite">
        {error && <p className="inline-error" role="alert">{error}</p>}
        {writtenOverview ? <section className="written-submit-overview">
          <p className="eyebrow">Write and explain</p><h1 ref={transitionHeading} tabIndex={-1}>{practiceBusy ? 'Reviewing your responses…' : 'Ready for review'}</h1>
          <p>{writtenAnsweredCount} answered · {writtenSkippedCount} skipped</p>
          <p>Margin will review your understanding, word usage, and grammar.</p>
          <div className="written-overview-list">{overviewDrafts.map(({ item, draft }) => <div key={item.id} className="written-overview-row"><div><strong>{item.selectedText}</strong><span>{completeDraft(draft) ? 'Answered' : item.writtenSkipped ? 'Skipped' : 'Not answered'}</span></div><button className="text-button" disabled={practiceBusy} onClick={() => editWrittenDraft(item.id)}>Edit</button></div>)}</div>
          {practice.writtenBatchStatus === 'failed' && <div className="practice-save-warning" role="alert"><p>{practice.writtenBatchError ?? 'Margin could not review these responses. Your writing remains saved.'}</p></div>}
          {practice.writtenBatchStatus === 'couldntSave' && <div className="practice-save-warning" role="alert"><p>{practice.writtenBatchError}</p><button className="secondary-button" disabled={practiceBusy} onClick={() => void submitWrittenBatch(true)}>{practiceBusy ? 'Saving…' : 'Retry saving'}</button></div>}
          <div className="practice-actions"><button className="secondary-button" disabled={practiceBusy || writtenItems.length === 0} onClick={() => editWrittenDraft(writtenItems[0].id)}>Return and edit</button><button className="primary" disabled={practiceBusy || writtenAnsweredCount === 0 || practice.writtenBatchStatus === 'couldntSave'} onClick={() => void submitWrittenBatch()}>{practiceBusy ? 'Reviewing your responses…' : practice.writtenBatchStatus === 'failed' ? 'Retry assessment' : 'Submit for review'}</button></div>
        </section> : writtenReviewItem && writtenReviewAttempt && (writtenReviewAttempt.status === 'ready' || writtenReviewAttempt.status === 'couldntSave') ? <article className="written-review-page">
          <button type="button" className="text-button written-review-all-results" onClick={returnToWrittenResults}>← All results</button>
          <header className="written-review-title">
            <h1 ref={transitionHeading} tabIndex={-1}>{writtenReviewItem.selectedText}</h1>
            <p>Word {writtenReviewIndex + 1} of {readyWrittenFeedback.length}</p>
          </header>
          <WrittenFeedback attempt={writtenReviewAttempt} onRevise={() => { setRevisingWrittenItemId(writtenReviewItem.id); setReviewingWrittenItemId(undefined); setWrittenMeaning(writtenReviewAttempt.meaningAnswer); setWrittenSentence(writtenReviewAttempt.sentenceAnswer) }} />
          {writtenReviewAttempt.status === 'couldntSave' && <div className="practice-save-warning" role="alert"><p>{writtenReviewAttempt.errorMessage}</p><button className="secondary-button" disabled={practiceBusy} onClick={() => void retryWrittenSave(writtenReviewAttempt)}>{practiceBusy ? 'Saving…' : 'Retry saving'}</button></div>}
          {writtenReviewItem.writtenAttempts.length > 1 && <details className="revision-history"><summary>Earlier responses ({writtenReviewItem.writtenAttempts.length - 1})</summary>{writtenReviewItem.writtenAttempts.slice(0, -1).map(attempt => <div key={attempt.id}><strong>Revision {attempt.revision + 1}</strong><p>{attempt.meaningAnswer}</p><p>{attempt.sentenceAnswer}</p></div>)}</details>}
          <nav className="written-review-navigation" aria-label="Written response navigation">
            <div>{writtenReviewIndex > 0 && <button type="button" className="text-button" onClick={() => moveWrittenReview(-1)}>← Previous word</button>}{writtenReviewIndex + 1 < readyWrittenFeedback.length && <button type="button" className="text-button" onClick={() => moveWrittenReview(1)}>Next word →</button>}</div>
            <button type="button" className="primary" onClick={returnToWrittenResults}>Back to results</button>
          </nav>
        </article> : currentWrittenItem ? <form className="practice-question written-question" onSubmit={event => { event.preventDefault(); if (revisingWrittenItemId) void submitWritten(); else nextWrittenDraft() }}>
          <p className="eyebrow">Use the meaning from your book</p><h1 ref={transitionHeading} tabIndex={-1}>{currentWrittenItem.selectedText}</h1>
          <blockquote>{currentWrittenItem.sourceSentence}</blockquote>
          <label>Explain its meaning in your own words.<textarea value={writtenMeaning} onChange={event => setWrittenMeaning(event.target.value)} maxLength={2000} rows={4} disabled={practiceBusy} /></label>
          <label>Write your own sentence using it.<textarea value={writtenSentence} onChange={event => setWrittenSentence(event.target.value)} maxLength={2000} rows={4} disabled={practiceBusy} /></label>
          <p className={`draft-status${writtenDraftState === 'error' ? ' is-error' : ''}`} role="status">{writtenDraftState === 'saved' ? 'Draft saved on this device' : 'Couldn’t save this device draft'}</p>
          {latestAttempt(currentWrittenItem)?.status === 'failed' && <div className="practice-save-warning" role="alert"><p>{latestAttempt(currentWrittenItem)?.errorMessage}</p>{latestAttempt(currentWrittenItem)?.errorCode === 'ai_not_configured' ? <p>Configure the provider, then reload this saved session.</p> : <p>Your writing is saved. Try again when you’re ready; Margin will not retry automatically.</p>}</div>}
          <div className="practice-actions"><button type="submit" className="primary" disabled={practiceBusy || !writtenMeaning.trim() || !writtenSentence.trim()}>{practiceBusy ? revisingWrittenItemId ? 'Reviewing revision…' : 'Saving…' : revisingWrittenItemId ? 'Submit revision' : writtenIndex + 1 === writtenItems.length ? 'Review responses' : 'Next word'}</button>{!revisingWrittenItemId && <button type="button" className="text-button" disabled={practiceBusy} onClick={() => void skipWritten()}>Skip this word</button>}</div>
        </form> : <div className="practice-unavailable" role="alert"><h1 ref={transitionHeading} tabIndex={-1}>Written practice is saved</h1><p>Reload the session to continue without generating new feedback.</p><div className="practice-actions"><button className="primary" onClick={() => void reloadPractice()}>Reload practice</button><button className="text-button" onClick={exitPractice}>Exit practice</button></div></div>}
      </section>
    </main>}

    {view === 'results' && practice && <main className="practice-page practice-results-view">
      <section className="practice-results" aria-labelledby="practice-results-title">
        <h1 id="practice-results-title" ref={transitionHeading} tabIndex={-1}>Practice results</h1>
        <p className="practice-results-description">{practice.writtenStartedAt ? 'Write and explain' : 'Quick quiz'} · {practice.writtenStartedAt ? writtenItems.length : practice.items.length} {(practice.writtenStartedAt ? writtenItems.length : practice.items.length) === 1 ? 'word' : 'words'}</p>
        {error && <p className="inline-error" role="alert">{error}</p>}
        {practice.mode !== 'written' && <><div className="result-counts" aria-label="Recognition results"><div><strong>{counts.correct}</strong><span>Correct</span></div><div><strong>{counts.incorrect}</strong><span>Incorrect</span></div><div><strong>{counts.skipped}</strong><span>Not sure</span></div></div>
        <p className="results-note">Recognition is one useful check. It does not by itself show mastery.</p>
        <div className="revisit-list"><h2>Words to revisit</h2>{practice.items.filter(item => item.answered && (!item.correct || item.skipped)).length === 0 ? <p>Nothing was marked for review in this session.</p> : practice.items.filter(item => item.answered && (!item.correct || item.skipped)).map(item => <article key={item.id}>
          <div><h3>{item.selectedText}</h3><span>{item.skipped ? 'Not sure' : 'Incorrect'}</span></div>
          {!item.skipped && <p>Your answer: <strong>{item.submittedAnswer}</strong></p>}
          {item.contextualMeaning && <p>{item.contextualMeaning}</p>}
          <button className="source-page" onClick={() => setPreviewPage(item.sourcePage)}>Source · PDF p. {item.sourcePage}</button>
        </article>)}</div></>}
        {practice.mode === 'legacy' && !practice.writtenStartedAt && <section className="written-invitation"><h2>Continue with your own words</h2><p>Explain and use up to three words. Margin starts with words marked incorrect or Not sure.</p><button className="primary" disabled={practiceBusy} onClick={() => void beginWritten()}>{practiceBusy ? 'Preparing…' : 'Continue to written practice'}</button></section>}
        {practice.writtenStartedAt && <WrittenPracticeResults items={writtenItems} onViewReview={openWrittenReview} />}
        <div className="practice-results-actions"><button className="primary" onClick={practice.status === 'completed' ? finishPractice : exitPractice}>Return to vocabulary notes</button><button className="secondary-button" onClick={openNewPractice}>Practise again</button></div>
      </section>
    </main>}
    {previewPage !== null && <Suspense fallback={null}><PdfPreview bookId={bookId} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}
  </div>
}
