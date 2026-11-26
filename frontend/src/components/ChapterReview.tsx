import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { continueChapterReview, explainReviewQuestionFeedback, explainReviewSummaryFeedback, retryChapterReview, retryChapterReviewBatchSave, retryChapterReviewSave, saveReviewQuestionDraft, saveReviewSummaryDraft, startChapterReview, submitChapterReviewBatch, submitReviewQuestion, submitReviewSummary } from '../api'
import { ChapterReviewSubmissionIds } from '../chapterReviewSubmission'
import type { BookDetail, Chapter, ChapterReview as Review } from '../types'
import { ChapterReviewFeedback } from './ChapterReviewFeedback'
import { CompletedChapterReview } from './CompletedChapterReview'

const PdfPreview = lazy(() => import('./PdfPreview'))
interface Props { book: BookDetail; chapter: Chapter; onBack: () => void; onContents: () => void; onContinue: () => void; onSplit: () => void }

export function ChapterReview({ book, chapter, onBack, onContents, onContinue, onSplit }: Props) {
  const [review, setReview] = useState<Review>()
  const [index, setIndex] = useState(0)
  const [text, setText] = useState('')
  const [editing, setEditing] = useState(false)
  const [results, setResults] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [explainingId, setExplainingId] = useState<string | null>(null)
  const [tooLarge, setTooLarge] = useState(false)
  const ids = useRef(new ChapterReviewSubmissionIds())
  const submitting = useRef(false)
  const key = `margin:chapter-review-position:${book.id}:${chapter.id}`
  const navigation = <nav className="review-navigation" aria-label="Chapter review navigation"><button className="text-button" onClick={onContents}>Back to contents</button><button className="text-button" onClick={onBack}>Back to reading</button></nav>

  const select = (value: Review, nextIndex: number) => {
    setReview(value); setIndex(nextIndex); setEditing(false)
    setText(nextIndex < value.questions.length ? value.questions[nextIndex].draft ?? value.questions[nextIndex].submittedText ?? '' : nextIndex === value.questions.length ? value.summary.draft ?? value.summary.submittedText ?? '' : '')
    try { sessionStorage.setItem(key, String(nextIndex)) } catch { /* optional */ }
  }
  useEffect(() => {
    let active = true; setBusy(true)
    void startChapterReview(book.id, chapter.id, crypto.randomUUID()).then(value => {
      if (!active) return
      let restored = value.questions.findIndex(item => !item.feedback); if (restored < 0) restored = value.questions.length
      try { const stored = Number(sessionStorage.getItem(key)); if (Number.isInteger(stored) && stored >= 0 && stored <= value.questions.length + 1) restored = stored } catch { /* optional */ }
      select(value, restored); setResults(value.status === 'completed' || value.status === 'needsrevisit')
    }).catch(reason => { if (active) { setTooLarge(reason instanceof Error && 'code' in reason && (reason as { code?: string }).code === 'review_section_too_large'); setError(reason instanceof Error ? reason.message : 'Could not prepare this review.') } }).finally(() => active && setBusy(false))
    return () => { active = false }
  }, [book.id, chapter.id])

  if (busy && !review) return <main className="review-page">{navigation}<h1>Preparing your review…</h1></main>
  if (!review) return <main className="review-page">{navigation}<h1>Couldn’t open this review</h1><p role="alert">{error}</p>{tooLarge && <button className="secondary-button" onClick={onSplit}>Split into smaller reading sections</button>}</main>
  if (review.generationStatus === 'failed') {
    const saveOnly = review.generationFailureCode === 'review_save_failed' && review.generationRecoveryToken
    return <main className="review-page">{navigation}<h1>{saveOnly ? 'Review ready to save' : 'Review preparation failed'}</h1><p>{review.generationFailure}</p><p>{saveOnly ? 'Retry saving reuses the prepared questions.' : 'Retry generation makes a new AI request only when you choose it.'}</p><button className="primary" disabled={busy} onClick={() => { setBusy(true); void (saveOnly ? retryChapterReviewSave(book.id, chapter.id, review.id, saveOnly) : retryChapterReview(book.id, chapter.id, review.id, crypto.randomUUID())).then(value => select(value, 0)).catch(reason => setError(reason.message)).finally(() => setBusy(false)) }}>{saveOnly ? 'Retry saving' : 'Retry generation'}</button></main>
  }
  const allFeedback = review.questions.every(item => item.feedback) && Boolean(review.summary.feedback)
  const explainQuestion = async (questionId: string) => { if (explainingId) return; setExplainingId(questionId); setError(''); try { setReview(await explainReviewQuestionFeedback(book.id, chapter.id, review.id, questionId, ids.current.get(`explain:${questionId}`, String(review.questions.find(x => x.id === questionId)?.revision)))) } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not explain this feedback. Your saved feedback is unchanged.') } finally { setExplainingId(null) } }
  const explainSummary = async () => { if (explainingId) return; setExplainingId('summary'); setError(''); try { setReview(await explainReviewSummaryFeedback(book.id, chapter.id, review.id, ids.current.get('explain:summary', String(review.summary.revision)))) } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not explain this feedback. Your saved feedback is unchanged.') } finally { setExplainingId(null) } }
  const openRevision = (nextIndex: number) => { setResults(false); select(review, nextIndex); setText(nextIndex < review.questions.length ? review.questions[nextIndex].submittedText ?? '' : review.summary.submittedText ?? ''); setEditing(true) }
  const continueFromResults = async () => { if (review.status !== 'needsrevisit') { onContinue(); return } setBusy(true); try { await continueChapterReview(book.id, chapter.id, review.id); onContinue() } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not unlock the next section.') } finally { setBusy(false) } }
  if ((results || review.status === 'completed') && allFeedback) return <>{error && <p className="inline-error" role="alert">{error}</p>}<CompletedChapterReview chapter={chapter} review={review} onContents={onContents} onContinue={() => void continueFromResults()} onPreviewPage={setPreviewPage} onExplainQuestion={questionId => void explainQuestion(questionId)} onExplainSummary={() => void explainSummary()} explainingId={explainingId} onReviseQuestion={openRevision} onReviseSummary={() => openRevision(review.questions.length)} />{previewPage !== null && <Suspense fallback={<div>Loading PDF…</div>}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}</>

  const summaryIndex = review.questions.length
  const overviewIndex = summaryIndex + 1
  const question = index < summaryIndex ? review.questions[index] : undefined
  const summary = index === summaryIndex
  const existingFeedback = question?.feedback ?? (summary ? review.summary.feedback : null)
  const save = async () => question ? saveReviewQuestionDraft(book.id, chapter.id, review.id, question.id, text) : saveReviewSummaryDraft(book.id, chapter.id, review.id, text)
  const advance = async () => {
    if (!text.trim()) { setMessage('Write what you understand, or enter “I don’t know” if you are unsure.'); return }
    setBusy(true); setError('')
    try { const value = await save(); select(value, index + 1) } catch { setError('Couldn’t save this draft. Your writing remains here; try again.') } finally { setBusy(false) }
  }
  const revise = async () => {
    if (!text.trim() || !existingFeedback || submitting.current) { if (!text.trim()) setMessage('Enter a response before submitting.'); return }
    submitting.current = true; setBusy(true)
    try {
      const value = question
        ? await submitReviewQuestion(book.id, chapter.id, review.id, question.id, text, ids.current.get(`question:${question.id}`, text))
        : await submitReviewSummary(book.id, chapter.id, review.id, text, ids.current.get(`summary:${review.id}`, text))
      setReview(value); setEditing(false); setResults(true)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not assess this revision. Your saved feedback is unchanged.') }
    finally { submitting.current = false; setBusy(false) }
  }
  const submitAll = async () => {
    if (submitting.current) return
    const responses = [...review.questions.map(item => ({ kind: 'question' as const, questionId: item.id, text: item.draft ?? item.submittedText ?? '', submissionId: ids.current.get(`question:${item.id}`, item.draft ?? item.submittedText ?? '') })), { kind: 'summary' as const, questionId: null, text: review.summary.draft ?? review.summary.submittedText ?? '', submissionId: ids.current.get(`summary:${review.id}`, review.summary.draft ?? review.summary.submittedText ?? '') }]
    if (responses.some(item => !item.text.trim())) { setMessage('Complete every response, or enter “I don’t know” when you are unsure.'); return }
    submitting.current = true; setBusy(true); setError('')
    try { const value = await submitChapterReviewBatch(book.id, chapter.id, review.id, ids.current.get(`batch:${review.id}`, responses.map(x => x.text).join('\n')), responses); setReview(value); setResults(true) }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not review these responses. Your drafts remain saved.') }
    finally { submitting.current = false; setBusy(false) }
  }

  return <main className="review-page">{navigation}<header className="review-header"><p className="eyebrow">{chapter.title}</p><h1>Review this section</h1></header>{error && <p className="inline-error" role="alert">{error}</p>}
    {index <= summaryIndex && <section className="review-card"><p className="review-progress">{question ? `Question ${index + 1} of ${summaryIndex}` : 'Summary'}</p><h2>{question?.prompt ?? review.summary.prompt}</h2><textarea aria-label={editing ? 'Revise your response' : 'Your response'} value={text} onChange={event => { setText(event.target.value); setMessage('') }} onBlur={() => { if (!editing) void save() }} rows={8} maxLength={6000} />{message && <p className="review-input-help">{message}</p>}{editing && existingFeedback && <div className="review-previous-feedback"><ChapterReviewFeedback submittedText={question?.submittedText ?? review.summary.submittedText} feedback={existingFeedback} onPreviewPage={setPreviewPage} /></div>}<div className="practice-actions"><button className="text-button" onClick={editing ? () => { setEditing(false); setText(question?.submittedText ?? review.summary.submittedText ?? '') } : onBack}>{editing ? 'Cancel revision' : 'Exit review'}</button><button className="primary" disabled={busy || !text.trim()} onClick={() => void (editing ? revise() : advance())}>{busy ? 'Saving…' : editing ? 'Submit revision' : summary ? 'Review answers' : 'Next question'}</button></div></section>}
    {index === overviewIndex && <section className="review-card"><p className="review-progress">Answer overview</p><h2>Review your responses</h2><p>Margin will review understanding and grammar separately.</p><div className="review-overview">{review.questions.map((item, i) => <div key={item.id}><strong>Question {i + 1}</strong><p>{item.draft ?? item.submittedText}</p><button className="text-button" onClick={() => select(review, i)}>Edit</button></div>)}<div><strong>Summary</strong><p>{review.summary.draft ?? review.summary.submittedText}</p><button className="text-button" onClick={() => select(review, summaryIndex)}>Edit</button></div></div>{review.batchFailure && <p className="inline-error" role="alert">{review.batchFailure}</p>}{review.batchFailureCode === 'review_batch_outcome_unknown' && <p className="review-input-help">Retry review is explicit and may make a new AI request after the current attempt expires.</p>}{message && <p>{message}</p>}<div className="practice-actions"><button className="text-button" onClick={onBack}>Exit review</button>{review.batchFailureCode === 'review_batch_save_failed' && review.batchRecoveryToken ? <button className="primary" disabled={busy} onClick={() => { setBusy(true); void retryChapterReviewBatchSave(book.id, chapter.id, review.id, review.batchRecoveryToken!).then(value => { setReview(value); setResults(true) }).catch(reason => setError(reason.message)).finally(() => setBusy(false)) }}>{busy ? 'Saving…' : 'Retry saving'}</button> : <button className="primary" disabled={busy} onClick={() => void submitAll()}>{busy ? 'Reviewing your responses…' : review.batchFailureCode === 'review_batch_outcome_unknown' ? 'Retry review' : 'Submit for review'}</button>}</div></section>}
    {review.status === 'needsrevisit' && allFeedback && <button className="secondary-button" onClick={() => void continueChapterReview(book.id, chapter.id, review.id).then(onContinue)}>Continue anyway</button>}
  </main>
}
