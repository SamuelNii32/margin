import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { continueChapterReview, retryChapterReview, retryChapterReviewSave, saveReviewQuestionDraft, saveReviewSummaryDraft, startChapterReview, submitReviewQuestion, submitReviewSummary } from '../api'
import { ChapterReviewSubmissionIds } from '../chapterReviewSubmission'
import type { BookDetail, Chapter, ChapterReview } from '../types'
import { ChapterReviewFeedback } from './ChapterReviewFeedback'
import { CompletedChapterReview } from './CompletedChapterReview'

const PdfPreview = lazy(() => import('./PdfPreview'))

interface Props { book: BookDetail; chapter: Chapter; onBack: () => void; onContents: () => void; onContinue: () => void; onSplit: () => void }

export function ChapterReview({ book, chapter, onBack, onContents, onContinue, onSplit }: Props) {
  const [review, setReview] = useState<ChapterReview>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [index, setIndex] = useState(0)
  const [answer, setAnswer] = useState('')
  const [summary, setSummary] = useState('')
  const [editing, setEditing] = useState(false)
  const [inputMessage, setInputMessage] = useState('')
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [tooLarge, setTooLarge] = useState(false)
  const draftRequest = useRef(0)
  const submitting = useRef(false)
  const submissionIds = useRef(new ChapterReviewSubmissionIds())
  const positionKey = `margin:chapter-review-position:${book.id}:${chapter.id}`

  const rememberIndex = (value: number) => {
    try { sessionStorage.setItem(positionKey, String(value)) } catch { /* Device storage is optional. */ }
  }

  const restoreReview = (value: ChapterReview) => {
    setReview(value)
    const unanswered = value.questions.findIndex(item => !item.feedback)
    let restored = unanswered >= 0 ? unanswered : value.questions.length
    try {
      const saved = Number(sessionStorage.getItem(positionKey))
      if (Number.isInteger(saved) && saved >= 0 && saved <= value.questions.length) restored = saved
    } catch { /* Resume safely without device storage. */ }
    setIndex(restored)
    setAnswer(restored < value.questions.length ? value.questions[restored].draft ?? value.questions[restored].submittedText ?? '' : '')
    setSummary(restored >= value.questions.length ? value.summary.draft ?? value.summary.submittedText ?? '' : '')
    setEditing(false)
  }

  useEffect(() => {
    let active = true
    setBusy(true)
    void startChapterReview(book.id, chapter.id, crypto.randomUUID())
      .then(value => { if (active) { restoreReview(value); setError('') } })
      .catch(reason => { if (active) { setTooLarge(reason instanceof Error && 'code' in reason && (reason as { code?: string }).code === 'review_section_too_large'); setError(reason instanceof Error ? reason.message : 'Could not prepare this review.') } })
      .finally(() => { if (active) setBusy(false) })
    return () => { active = false }
  }, [book.id, chapter.id])

  const question = review?.questions[index]
  const questionFeedback = question?.feedback
  const allQuestionsAnswered = Boolean(review?.questions.every(item => item.feedback))
  const summaryFeedback = review?.summary.feedback
  const currentText = question ? answer : summary

  const saveDraft = async () => {
    if (!review) return
    const request = ++draftRequest.current
    try {
      const next = question
        ? await saveReviewQuestionDraft(book.id, chapter.id, review.id, question.id, answer)
        : await saveReviewSummaryDraft(book.id, chapter.id, review.id, summary)
      if (request === draftRequest.current) setReview(next)
    } catch { setError('Couldn’t save this draft. Your text remains here; try again.') }
  }

  const submit = async () => {
    if (!review || submitting.current) return
    if (!currentText.trim()) {
      setInputMessage('Write what you understand, or enter “I don’t know” if you are unsure.')
      return
    }
    submitting.current = true
    draftRequest.current++
    setBusy(true); setError(''); setInputMessage('')
    try {
      const target = question ? `question:${question.id}` : `summary:${review.id}`
      const submissionId = submissionIds.current.get(target, currentText)
      const next = question
        ? await submitReviewQuestion(book.id, chapter.id, review.id, question.id, currentText, submissionId)
        : await submitReviewSummary(book.id, chapter.id, review.id, currentText, submissionId)
      setReview(next)
      setEditing(false)
      rememberIndex(index)
      if (question) setAnswer(next.questions.find(item => item.id === question.id)?.submittedText ?? currentText)
      else setSummary(next.summary.submittedText ?? currentText)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save this answer. Your writing remains available to retry.') }
    finally { submitting.current = false; setBusy(false) }
  }

  const next = () => {
    if (!review) return
    const nextIndex = index + 1
    setEditing(false); setInputMessage('')
    setAnswer(nextIndex < review.questions.length ? review.questions[nextIndex].draft ?? '' : '')
    setSummary(nextIndex >= review.questions.length ? review.summary.draft ?? '' : '')
    setIndex(nextIndex)
    rememberIndex(nextIndex)
  }
  const revise = () => {
    setError(''); setInputMessage('')
    if (question) { setAnswer(question.submittedText ?? ''); setEditing(true) }
    else { setSummary(review?.summary.submittedText ?? ''); setEditing(true) }
  }
  const cancelRevision = () => {
    setEditing(false); setInputMessage('')
    if (question) setAnswer(question.submittedText ?? '')
    else setSummary(review?.summary.submittedText ?? '')
  }
  const continueAnyway = async () => {
    if (!review) return
    setBusy(true); setError('')
    try { await continueChapterReview(book.id, chapter.id, review.id); onContinue() }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not unlock the next section.') }
    finally { setBusy(false) }
  }

  const navigation = <nav className="review-navigation" aria-label="Chapter review navigation"><button className="text-button" onClick={onContents}>Back to contents</button><button className="text-button" onClick={onBack}>Back to reading</button></nav>
  if (busy && !review) return <main className="review-page">{navigation}<p className="eyebrow">Chapter review</p><h1>Preparing your review…</h1><p>Margin is preparing questions from this section.</p></main>
  if (!review) return <main className="review-page">{navigation}<h1>Couldn’t open this review</h1><p className="inline-error" role="alert">{error || 'This review is unavailable or was removed.'}</p>{tooLarge && <p>This review needs the complete section text. Margin will keep the source intact if you divide it into smaller reading sections.</p>}<div className="practice-actions">{tooLarge && <button className="primary" onClick={onSplit}>Split into smaller reading sections</button>}</div></main>
  if (review.generationStatus === 'failed') {
    const retryingSave = review.generationFailureCode === 'review_save_failed' && Boolean(review.generationRecoveryToken)
    return <main className="review-page">{navigation}<p className="eyebrow">Chapter review</p><h1>{retryingSave ? 'Review ready to save' : 'Review preparation failed'}</h1><p role="alert">{review.generationFailure || 'Margin could not prepare this review.'}</p><p>{retryingSave ? 'Retry saving will reuse the review already prepared. It will not call the AI provider again.' : 'Retry generation will make a new AI request only when you choose it.'}</p>{error && <p className="inline-error" role="alert">{error}</p>}<button className="primary" disabled={busy} onClick={() => {
      setBusy(true); setError('')
      const request = retryingSave
        ? retryChapterReviewSave(book.id, chapter.id, review.id, review.generationRecoveryToken!)
        : retryChapterReview(book.id, chapter.id, review.id, crypto.randomUUID())
      void request.then(restoreReview).catch(reason => setError(reason instanceof Error ? reason.message : 'Could not retry this review.')).finally(() => setBusy(false))
    }}>{busy ? (retryingSave ? 'Saving…' : 'Generating…') : (retryingSave ? 'Retry saving' : 'Retry generation')}</button></main>
  }

  if (review.status === 'completed') return <>
    <CompletedChapterReview chapter={chapter} review={review} onContents={onContents} onContinue={onContinue} onPreviewPage={setPreviewPage} />
    {previewPage !== null && <Suspense fallback={<div className="pdf-preview-loading">Loading PDF…</div>}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}
  </>

  const showingSummary = index >= review.questions.length
  const feedback = questionFeedback ?? summaryFeedback
  const answerHelp = !currentText.trim() ? 'Write what you understand, or enter “I don’t know” if you are unsure.' : inputMessage

  const editor = (kind: 'answer' | 'summary') => <>
    <textarea aria-label={editing ? `Revise your ${kind}` : `Your ${kind}`} aria-describedby={`review-${kind}-help`} value={kind === 'answer' ? answer : summary} onChange={event => { kind === 'answer' ? setAnswer(event.target.value) : setSummary(event.target.value); setInputMessage('') }} onBlur={() => void saveDraft()} rows={kind === 'answer' ? 7 : 9} maxLength={6000} />
    {answerHelp && <p id={`review-${kind}-help`} className="review-input-help">{answerHelp}</p>}
    {editing && feedback && <div className="review-previous-feedback"><p className="eyebrow">Saved response and feedback</p><ChapterReviewFeedback submittedText={kind === 'answer' ? question?.submittedText ?? null : review.summary.submittedText} feedback={feedback} onPreviewPage={setPreviewPage} /></div>}
    <div className="practice-actions"><button className="text-button" onClick={editing ? cancelRevision : onBack}>{editing ? 'Cancel revision' : 'Exit review'}</button><button className="primary" disabled={busy || !currentText.trim() || (kind === 'summary' && !allQuestionsAnswered)} onClick={() => void submit()}>{busy ? 'Saving…' : editing ? 'Submit revision' : kind === 'answer' ? 'Submit answer' : 'Submit summary'}</button></div>
  </>

  return <main className="review-page" aria-live="polite">
    {navigation}<header className="review-header"><div><p className="eyebrow">{chapter.title}</p><h1>{chapter.kind === 'chapter' ? 'Review this chapter' : 'Review this section'}</h1></div></header>
    {error && <p className="inline-error" role="alert">{error}</p>}
    {!showingSummary && question && <section className="review-card">
      <p className="review-progress">Question {index + 1} of {review.questions.length}</p><h2>{question.prompt}</h2>
      {questionFeedback && !editing ? <><ChapterReviewFeedback submittedText={question.submittedText} feedback={questionFeedback} onPreviewPage={setPreviewPage} /><div className="practice-actions"><button className="secondary-button" onClick={revise}>Revise response</button><button className="primary" onClick={next}>{index + 1 === review.questions.length ? 'Continue to summary' : 'Next question'}</button></div></> : editor('answer')}
    </section>}
    {showingSummary && <section className="review-card">
      <p className="review-progress">Summary</p><h2>{review.summary.prompt}</h2>
      {summaryFeedback && !editing ? <><ChapterReviewFeedback submittedText={review.summary.submittedText} feedback={summaryFeedback} onPreviewPage={setPreviewPage} /><div className="practice-actions">{review.status === 'needsrevisit' && <button className="secondary-button" disabled={busy} onClick={revise}>Revise response</button>}{review.status === 'needsrevisit' && <button className="primary" disabled={busy} onClick={() => void continueAnyway()}>Continue anyway</button>}</div></> : editor('summary')}
    </section>}
    {previewPage !== null && <Suspense fallback={<div className="pdf-preview-loading">Loading PDF…</div>}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}
  </main>
}
