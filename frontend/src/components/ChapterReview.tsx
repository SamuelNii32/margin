import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { continueChapterReview, explainReviewQuestionFeedback, explainReviewSummaryFeedback, retryChapterReview, retryChapterReviewBatchSave, retryChapterReviewSave, saveReviewQuestionDraft, saveReviewSummaryDraft, startChapterReview, submitChapterReviewBatch } from '../api'
import { loadChapterReviewDrafts, saveChapterReviewDrafts, type ChapterReviewRevisionDraft } from '../chapterReviewDrafts'
import { resolveChapterReviewInteraction } from '../chapterReviewFlow'
import { ChapterReviewSubmissionIds } from '../chapterReviewSubmission'
import type { BookDetail, Chapter, ChapterReview as Review } from '../types'
import { CompletedChapterReview } from './CompletedChapterReview'

const PdfPreview = lazy(() => import('./PdfPreview'))
interface Props { book: BookDetail; chapter: Chapter; accountId: string; onBack: () => void; onContents: () => void; onContinue: () => void; onSplit: () => void }

export function ChapterReview({ book, chapter, accountId, onBack, onContents, onContinue, onSplit }: Props) {
  const [review, setReview] = useState<Review>()
  const [index, setIndex] = useState(0)
  const [resultIndex, setResultIndex] = useState(0)
  const [text, setText] = useState('')
  const [revisionDrafts, setRevisionDrafts] = useState<Record<string, ChapterReviewRevisionDraft>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [explainingId, setExplainingId] = useState<string | null>(null)
  const [tooLarge, setTooLarge] = useState(false)
  const ids = useRef(new ChapterReviewSubmissionIds())
  const submitting = useRef(false)
  const positionKey = `margin:chapter-review-position:${accountId}:${book.id}:${chapter.id}`
  const legacyPositionKey = `margin:chapter-review-position:${book.id}:${chapter.id}`
  const navigation = <nav className="review-navigation" aria-label="Chapter review navigation"><button className="text-button" onClick={onContents}>Back to contents</button><button className="text-button" onClick={onBack}>Back to reading</button></nav>

  const itemKey = (value: Review, itemIndex: number) => itemIndex < value.questions.length ? value.questions[itemIndex].id : 'summary'
  const submittedAt = (value: Review, itemIndex: number) => itemIndex < value.questions.length ? value.questions[itemIndex].submittedText ?? '' : value.summary.submittedText ?? ''
  const revisionAt = (value: Review, itemIndex: number) => itemIndex < value.questions.length ? value.questions[itemIndex].revision : value.summary.revision
  const storeRevisionDrafts = (value: Review, drafts: Record<string, ChapterReviewRevisionDraft>) => {
    setRevisionDrafts(drafts)
    if (!accountId) return
    try { saveChapterReviewDrafts(window.localStorage, accountId, book.id, value.id, drafts) } catch { /* server drafts remain available */ }
  }
  const restoreRevisionDrafts = (value: Review) => {
    const server: Record<string, ChapterReviewRevisionDraft> = {}
    for (const question of value.questions) if (question.feedback && question.draft !== null && question.revision !== null) server[question.id] = { text: question.draft, baseRevision: question.revision }
    if (value.summary.feedback && value.summary.draft !== null && value.summary.revision !== null) server.summary = { text: value.summary.draft, baseRevision: value.summary.revision }
    let local: Record<string, ChapterReviewRevisionDraft> = {}
    if (accountId) try { local = loadChapterReviewDrafts(window.localStorage, accountId, book.id, value.id) } catch { /* optional local recovery */ }
    const validLocal = Object.fromEntries(Object.entries(local).filter(([key, draft]) => {
      const itemIndex = key === 'summary' ? value.questions.length : value.questions.findIndex(item => item.id === key)
      return itemIndex >= 0 && revisionAt(value, itemIndex) === draft.baseRevision
    }))
    storeRevisionDrafts(value, { ...server, ...validLocal })
  }
  const select = (value: Review, nextIndex: number) => {
    setReview(value); setIndex(nextIndex)
    setText(nextIndex < value.questions.length ? value.questions[nextIndex].draft ?? value.questions[nextIndex].submittedText ?? '' : nextIndex === value.questions.length ? value.summary.draft ?? value.summary.submittedText ?? '' : '')
    try { sessionStorage.setItem(positionKey, String(nextIndex)) } catch { /* optional */ }
  }
  useEffect(() => {
    let active = true; setBusy(true)
    void startChapterReview(book.id, chapter.id, crypto.randomUUID()).then(value => {
      if (!active) return
      let stored: number | undefined
      try {
        const current = sessionStorage.getItem(positionKey)
        const legacy = current === null ? sessionStorage.getItem(legacyPositionKey) : null
        const candidate = Number(current ?? legacy)
        if ((current !== null || legacy !== null) && Number.isInteger(candidate)) stored = candidate
        if (legacy !== null) { sessionStorage.setItem(positionKey, legacy); sessionStorage.removeItem(legacyPositionKey) }
      } catch { /* optional */ }
      const interaction = resolveChapterReviewInteraction(value, stored)
      select(value, interaction.draftIndex); restoreRevisionDrafts(value)
    }).catch(reason => { if (active) { setTooLarge(reason instanceof Error && 'code' in reason && (reason as { code?: string }).code === 'review_section_too_large'); setError(reason instanceof Error ? reason.message : 'Could not prepare this review.') } }).finally(() => active && setBusy(false))
    return () => { active = false }
  }, [accountId, book.id, chapter.id])

  if (busy && !review) return <main className="review-page">{navigation}<h1>Preparing your review…</h1></main>
  if (!review) return <main className="review-page">{navigation}<h1>Couldn’t open this review</h1><p role="alert">{error}</p>{tooLarge && <button className="secondary-button" onClick={onSplit}>Split into smaller reading sections</button>}</main>
  if (review.generationStatus === 'failed') {
    const saveOnly = review.generationFailureCode === 'review_save_failed' && review.generationRecoveryToken
    return <main className="review-page">{navigation}<h1>{saveOnly ? 'Review ready to save' : 'Review preparation failed'}</h1><p>{review.generationFailure}</p><p>{saveOnly ? 'Retry saving reuses the prepared questions.' : 'Retry generation makes a new AI request only when you choose it.'}</p><button className="primary" disabled={busy} onClick={() => { setBusy(true); void (saveOnly ? retryChapterReviewSave(book.id, chapter.id, review.id, saveOnly) : retryChapterReview(book.id, chapter.id, review.id, crypto.randomUUID())).then(value => select(value, 0)).catch(reason => setError(reason.message)).finally(() => setBusy(false)) }}>{saveOnly ? 'Retry saving' : 'Retry generation'}</button></main>
  }
  const allFeedback = review.questions.every(item => item.feedback) && Boolean(review.summary.feedback)
  const explainQuestion = async (questionId: string) => { if (explainingId) return; setExplainingId(questionId); setError(''); try { setReview(await explainReviewQuestionFeedback(book.id, chapter.id, review.id, questionId, ids.current.get(`explain:${questionId}`, String(review.questions.find(x => x.id === questionId)?.revision)))) } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not explain this feedback. Your saved feedback is unchanged.') } finally { setExplainingId(null) } }
  const explainSummary = async () => { if (explainingId) return; setExplainingId('summary'); setError(''); try { setReview(await explainReviewSummaryFeedback(book.id, chapter.id, review.id, ids.current.get('explain:summary', String(review.summary.revision)))) } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not explain this feedback. Your saved feedback is unchanged.') } finally { setExplainingId(null) } }
  const continueFromResults = async () => { if (review.status !== 'needsrevisit') { onContinue(); return } setBusy(true); try { await continueChapterReview(book.id, chapter.id, review.id); onContinue() } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not unlock the next section.') } finally { setBusy(false) } }

  const persistRevisionDraft = async (itemIndex: number, drafts = revisionDrafts) => {
    const key = itemKey(review, itemIndex); const draft = drafts[key]
    if (!draft) return review
    return itemIndex < review.questions.length
      ? saveReviewQuestionDraft(book.id, chapter.id, review.id, review.questions[itemIndex].id, draft.text)
      : saveReviewSummaryDraft(book.id, chapter.id, review.id, draft.text)
  }
  const navigateResults = async (nextIndex: number) => {
    if (busy || nextIndex < 0 || nextIndex > review.questions.length) return
    setBusy(true); setError('')
    try { if (revisionDrafts[itemKey(review, resultIndex)]) setReview(await persistRevisionDraft(resultIndex)); setResultIndex(nextIndex) }
    catch { setResultIndex(nextIndex); setError('Couldn’t save this revision draft to the server. Your writing remains on this device; try again.') }
    finally { setBusy(false) }
  }
  const beginRevision = () => {
    const key = itemKey(review, resultIndex)
    if (revisionDrafts[key]) return
    const revision = revisionAt(review, resultIndex)
    if (revision === null) return
    storeRevisionDrafts(review, { ...revisionDrafts, [key]: { text: submittedAt(review, resultIndex), baseRevision: revision } })
  }
  const changeRevision = (nextText: string) => {
    const key = itemKey(review, resultIndex); const existing = revisionDrafts[key]
    if (!existing) return
    storeRevisionDrafts(review, { ...revisionDrafts, [key]: { ...existing, text: nextText } })
  }
  const cancelRevision = async () => {
    const key = itemKey(review, resultIndex); const next = { ...revisionDrafts }; delete next[key]; storeRevisionDrafts(review, next)
    try { setReview(resultIndex < review.questions.length ? await saveReviewQuestionDraft(book.id, chapter.id, review.id, review.questions[resultIndex].id, '') : await saveReviewSummaryDraft(book.id, chapter.id, review.id, '')) } catch { /* local cancellation remains safe */ }
  }
  const changedRevisionEntries = Object.entries(revisionDrafts).filter(([key, draft]) => {
    const itemIndex = key === 'summary' ? review.questions.length : review.questions.findIndex(item => item.id === key)
    return itemIndex >= 0 && draft.text.trim() !== submittedAt(review, itemIndex).trim()
  })
  const submitRevisions = async () => {
    if (submitting.current || changedRevisionEntries.length === 0) return
    if (changedRevisionEntries.some(([, draft]) => !draft.text.trim())) { setError('Write a response, or enter “I don’t know” if you are unsure.'); return }
    const responses = changedRevisionEntries.map(([key, draft]) => {
      return { kind: key === 'summary' ? 'summary' as const : 'question' as const, questionId: key === 'summary' ? null : key,
        text: draft.text, submissionId: ids.current.get(`revision:${key}`, `${draft.baseRevision}:${draft.text}`), baseRevision: draft.baseRevision }
    })
    submitting.current = true; setBusy(true); setError('')
    try {
      for (const [key] of changedRevisionEntries) await persistRevisionDraft(key === 'summary' ? review.questions.length : review.questions.findIndex(item => item.id === key))
      const fingerprint = responses.map(item => `${item.kind}:${item.questionId}:${item.baseRevision}:${item.text}`).join('\n')
      const value = await submitChapterReviewBatch(book.id, chapter.id, review.id, ids.current.get(`revision-batch:${review.id}`, fingerprint), responses)
      setReview(value)
      if (!value.batchFailureCode) {
        const next = { ...revisionDrafts }; for (const [key] of changedRevisionEntries) delete next[key]; storeRevisionDrafts(value, next)
      }
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not review these revisions. Your saved responses and drafts are unchanged.') }
    finally { submitting.current = false; setBusy(false) }
  }
  const retryRevisionSave = async () => {
    if (!review.batchRecoveryToken) return
    setBusy(true); setError('')
    try {
      const value = await retryChapterReviewBatchSave(book.id, chapter.id, review.id, review.batchRecoveryToken)
      setReview(value); const next = { ...revisionDrafts }; for (const [key] of changedRevisionEntries) delete next[key]; storeRevisionDrafts(value, next)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save the prepared revision feedback.') }
    finally { setBusy(false) }
  }
  if (resolveChapterReviewInteraction(review).mode === 'results' && allFeedback) {
    const currentKey = itemKey(review, resultIndex); const currentDraft = revisionDrafts[currentKey]
    return <>{error && <p className="inline-error" role="alert">{error}</p>}<CompletedChapterReview chapter={chapter} review={review} currentIndex={resultIndex}
      editing={Boolean(currentDraft)} draftText={currentDraft?.text ?? submittedAt(review, resultIndex)} changedCount={changedRevisionEntries.length} busy={busy}
      onContents={onContents} onContinue={() => void continueFromResults()} onNavigate={next => void navigateResults(next)} onPreviewPage={setPreviewPage}
      onExplainQuestion={questionId => void explainQuestion(questionId)} onExplainSummary={() => void explainSummary()} explainingId={explainingId}
      onBeginRevision={beginRevision} onDraftChange={changeRevision} onCancelRevision={() => void cancelRevision()} onSubmitRevisions={() => void submitRevisions()}
      onRetrySave={review.batchFailureCode === 'review_batch_save_failed' && review.batchRecoveryToken ? () => void retryRevisionSave() : undefined} />
      {previewPage !== null && <Suspense fallback={<div>Loading PDF…</div>}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}</>
  }

  const summaryIndex = review.questions.length
  const overviewIndex = summaryIndex + 1
  const question = index < summaryIndex ? review.questions[index] : undefined
  const summary = index === summaryIndex
  const save = async () => question ? saveReviewQuestionDraft(book.id, chapter.id, review.id, question.id, text) : saveReviewSummaryDraft(book.id, chapter.id, review.id, text)
  const advance = async () => {
    if (!text.trim()) { setMessage('Write what you understand, or enter “I don’t know” if you are unsure.'); return }
    setBusy(true); setError('')
    try { const value = await save(); select(value, index + 1) } catch { setError('Couldn’t save this draft. Your writing remains here; try again.') } finally { setBusy(false) }
  }
  const submitAll = async () => {
    if (submitting.current) return
    const responses = [...review.questions.map(item => ({ kind: 'question' as const, questionId: item.id, text: item.draft ?? item.submittedText ?? '', submissionId: ids.current.get(`question:${item.id}`, item.draft ?? item.submittedText ?? ''), baseRevision: item.revision })), { kind: 'summary' as const, questionId: null, text: review.summary.draft ?? review.summary.submittedText ?? '', submissionId: ids.current.get(`summary:${review.id}`, review.summary.draft ?? review.summary.submittedText ?? ''), baseRevision: review.summary.revision }]
    if (responses.some(item => !item.text.trim())) { setMessage('Complete every response, or enter “I don’t know” when you are unsure.'); return }
    submitting.current = true; setBusy(true); setError('')
    try { const value = await submitChapterReviewBatch(book.id, chapter.id, review.id, ids.current.get(`batch:${review.id}`, responses.map(x => x.text).join('\n')), responses); setReview(value); setResultIndex(0) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not review these responses. Your drafts remain saved.') }
    finally { submitting.current = false; setBusy(false) }
  }

  return <main className="review-page">{navigation}<header className="review-header"><p className="eyebrow">{chapter.title}</p><h1>Review this section</h1></header>{error && <p className="inline-error" role="alert">{error}</p>}
    {index <= summaryIndex && <section className="review-card"><p className="review-progress">{question ? `Question ${index + 1} of ${summaryIndex}` : 'Summary'}</p><h2>{question?.prompt ?? review.summary.prompt}</h2><textarea aria-label="Your response" value={text} onChange={event => { setText(event.target.value); setMessage('') }} onBlur={() => void save()} rows={8} maxLength={6000} />{message && <p className="review-input-help">{message}</p>}<div className="practice-actions"><button className="text-button" onClick={onBack}>Exit review</button><button className="primary" disabled={busy || !text.trim()} onClick={() => void advance()}>{busy ? 'Saving…' : summary ? 'Review answers' : 'Next question'}</button></div></section>}
    {index === overviewIndex && <section className="review-card"><p className="review-progress">Answer overview</p><h2>Review your responses</h2><p>Margin will review understanding and writing separately.</p><div className="review-overview">{review.questions.map((item, i) => <div key={item.id}><strong>Question {i + 1}</strong><p>{item.draft ?? item.submittedText}</p><button className="text-button" onClick={() => select(review, i)}>Edit</button></div>)}<div><strong>Summary</strong><p>{review.summary.draft ?? review.summary.submittedText}</p><button className="text-button" onClick={() => select(review, summaryIndex)}>Edit</button></div></div>{review.batchFailure && <p className="inline-error" role="alert">{review.batchFailure}</p>}{review.batchFailureCode === 'review_batch_outcome_unknown' && <p className="review-input-help">Retry review is explicit and may make a new AI request after the current attempt expires.</p>}{message && <p>{message}</p>}<div className="practice-actions"><button className="text-button" onClick={onBack}>Exit review</button>{review.batchFailureCode === 'review_batch_save_failed' && review.batchRecoveryToken ? <button className="primary" disabled={busy} onClick={() => { setBusy(true); void retryChapterReviewBatchSave(book.id, chapter.id, review.id, review.batchRecoveryToken!).then(value => setReview(value)).catch(reason => setError(reason.message)).finally(() => setBusy(false)) }}>{busy ? 'Saving…' : 'Retry saving'}</button> : <button className="primary" disabled={busy} onClick={() => void submitAll()}>{busy ? 'Reviewing your responses…' : review.batchFailureCode === 'review_batch_outcome_unknown' ? 'Retry review' : 'Submit for review'}</button>}</div></section>}
  </main>
}
