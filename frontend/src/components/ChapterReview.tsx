import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { continueChapterReview, retryChapterReview, retryChapterReviewSave, saveReviewQuestionDraft, saveReviewSummaryDraft, startChapterReview, submitReviewQuestion, submitReviewSummary } from '../api'
import type { BookDetail, Chapter, ChapterReview } from '../types'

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
  const [previewPage, setPreviewPage] = useState<number | null>(null)
  const [tooLarge, setTooLarge] = useState(false)
  const draftRequest = useRef(0)

  const applyReview = (value: ChapterReview) => {
    setReview(value)
    const unanswered = value.questions.findIndex(item => !item.feedback)
    setIndex(unanswered >= 0 ? unanswered : value.questions.length)
    setAnswer(unanswered >= 0 ? value.questions[unanswered].draft ?? '' : '')
    setSummary(unanswered >= 0 ? '' : value.summary.draft ?? '')
    setEditing(false)
  }

  useEffect(() => {
    let active = true
    setBusy(true)
    void startChapterReview(book.id, chapter.id, crypto.randomUUID())
      .then(value => { if (active) { applyReview(value); setError('') } })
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
      if (request === draftRequest.current) applyReview(next)
    } catch { setError('Couldn’t save this draft. Your text remains here; try again.') }
  }

  const submit = async () => {
    if (!review || !currentText.trim()) return
    draftRequest.current++
    setBusy(true); setError('')
    try {
      const next = question
        ? await submitReviewQuestion(book.id, chapter.id, review.id, question.id, currentText, crypto.randomUUID())
        : await submitReviewSummary(book.id, chapter.id, review.id, currentText, crypto.randomUUID())
      applyReview(next)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save this answer. Your writing remains available to retry.') }
    finally { setBusy(false) }
  }

  const next = () => {
    if (!review) return
    const nextIndex = index + 1
    setEditing(false)
    setAnswer(nextIndex < review.questions.length ? review.questions[nextIndex].draft ?? '' : '')
    setSummary(nextIndex >= review.questions.length ? review.summary.draft ?? '' : '')
    setIndex(nextIndex)
  }
  const revise = () => {
    if (question) { setAnswer(question.submittedText ?? ''); setEditing(true) }
    else { setSummary(review?.summary.submittedText ?? ''); setEditing(true) }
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
      void request.then(applyReview).catch(reason => setError(reason instanceof Error ? reason.message : 'Could not retry this review.')).finally(() => setBusy(false))
    }}>{busy ? (retryingSave ? 'Saving…' : 'Generating…') : (retryingSave ? 'Retry saving' : 'Retry generation')}</button></main>
  }

  const showingSummary = index >= review.questions.length
  const feedback = editing ? undefined : questionFeedback ?? summaryFeedback
  const sourceLinks = (pages: number[]) => pages.length > 0 && <p className="review-source">Source: {pages.map(page => <button key={page} className="source-page" onClick={() => setPreviewPage(page)} aria-label={`Preview original PDF page ${page}`}>PDF p. {page}</button>)}</p>

  return <main className="review-page" aria-live="polite">
    {navigation}<header className="review-header"><div><p className="eyebrow">{chapter.title}</p><h1>{chapter.kind === 'chapter' ? 'Review this chapter' : 'Review this section'}</h1></div></header>
    {error && <p className="inline-error" role="alert">{error}</p>}
    {!showingSummary && question && <section className="review-card">
      <p className="review-progress">Question {index + 1} of {review.questions.length}</p><h2>{question.prompt}</h2>
      {feedback ? <><section className="review-writing-card"><h3>You wrote</h3><p>{question.submittedText}</p></section><section className="review-feedback-card"><h3>Margin’s feedback</h3><h4>{feedback.status === 'understood' ? 'Understanding' : 'Understanding · revisit this idea'}</h4><p>{feedback.understandingFeedback}</p><h4>Grammar</h4><p>{feedback.grammarFeedback}</p>{sourceLinks(feedback.sourcePages)}</section><div className="practice-actions"><button className="secondary-button" onClick={revise}>Revise answer</button><button className="primary" onClick={next}>{index + 1 === review.questions.length ? 'Continue to summary' : 'Next question'}</button></div></> : <><textarea aria-label="Your answer" value={answer} onChange={event => setAnswer(event.target.value)} onBlur={() => void saveDraft()} rows={7} maxLength={6000} /><div className="practice-actions"><button className="text-button" onClick={onBack}>Exit review</button><button className="primary" disabled={busy || !answer.trim()} onClick={() => void submit()}>{busy ? 'Saving…' : 'Submit answer'}</button></div></>}
    </section>}
    {showingSummary && <section className="review-card">
      <p className="review-progress">Summary</p><h2>{review.summary.prompt}</h2>
      {summaryFeedback ? <><section className="review-writing-card"><h3>You wrote</h3><p>{review.summary.submittedText}</p></section><section className="review-feedback-card"><h3>Margin’s feedback</h3><h4>{summaryFeedback.status === 'understood' ? 'Understanding' : 'Understanding · revisit this idea'}</h4><p>{summaryFeedback.understandingFeedback}</p><h4>Grammar</h4><p>{summaryFeedback.grammarFeedback}</p>{sourceLinks(summaryFeedback.sourcePages)}</section><div className="practice-actions">{review.status === 'needsrevisit' && <button className="secondary-button" disabled={busy} onClick={revise}>Revise response</button>}{review.status === 'needsrevisit' && <button className="primary" disabled={busy} onClick={() => void continueAnyway()}>Continue anyway</button>}{review.status === 'completed' && <button className="primary" onClick={onContinue}>Continue reading</button>}</div></> : <><textarea aria-label="Your summary" value={summary} onChange={event => setSummary(event.target.value)} onBlur={() => void saveDraft()} rows={9} maxLength={6000} /><div className="practice-actions"><button className="text-button" onClick={onBack}>Exit review</button><button className="primary" disabled={busy || !summary.trim() || !allQuestionsAnswered} onClick={() => void submit()}>{busy ? 'Saving…' : 'Submit summary'}</button></div></>}
    </section>}
    {previewPage !== null && <Suspense fallback={<div className="pdf-preview-loading">Loading PDF…</div>}><PdfPreview bookId={book.id} initialPage={previewPage} onClose={() => setPreviewPage(null)} /></Suspense>}
  </main>
}
