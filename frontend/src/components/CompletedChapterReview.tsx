import type { Chapter, ChapterReview } from '../types'
import { ChapterReviewFeedback } from './ChapterReviewFeedback'

interface Props {
  chapter: Chapter
  review: ChapterReview
  currentIndex: number
  editing: boolean
  draftText: string
  changedCount: number
  busy: boolean
  onContents: () => void
  onContinue: () => void
  onNavigate: (index: number) => void
  onPreviewPage: (page: number) => void
  onExplainQuestion?: (questionId: string) => void
  onExplainSummary?: () => void
  explainingId?: string | null
  onBeginRevision: () => void
  onDraftChange: (text: string) => void
  onCancelRevision: () => void
  onSubmitRevisions: () => void
  onRetrySave?: () => void
}

export function CompletedChapterReview({ chapter, review, currentIndex, editing, draftText, changedCount, busy,
  onContents, onContinue, onNavigate, onPreviewPage, onExplainQuestion, onExplainSummary, explainingId,
  onBeginRevision, onDraftChange, onCancelRevision, onSubmitRevisions, onRetrySave }: Props) {
  const total = review.questions.length + 1
  const safeIndex = Math.min(Math.max(currentIndex, 0), total - 1)
  const question = safeIndex < review.questions.length ? review.questions[safeIndex] : undefined
  const summary = question ? undefined : review.summary
  const submittedText = question?.submittedText ?? summary?.submittedText ?? null
  const feedback = question?.feedback ?? summary?.feedback ?? null
  const progress = question ? `Question ${safeIndex + 1} of ${review.questions.length}` : `Summary · ${total} of ${total}`
  const prompt = question?.prompt ?? review.summary.prompt
  return <main className="review-page review-completed-page">
    <nav className="review-navigation" aria-label="Completed review navigation"><button className="text-button" onClick={onContents}>Back to contents</button></nav>
    <header className="review-completed-header"><p className="eyebrow">{chapter.title}</p><h1>Review results</h1><p>Revisit saved answers and feedback without reassessing your work.</p></header>
    <nav className="review-result-tabs" aria-label="Review result items">
      {review.questions.map((item, index) => <button key={item.id} className={safeIndex === index ? 'active' : ''} aria-current={safeIndex === index ? 'step' : undefined} onClick={() => onNavigate(index)}>Question {index + 1}</button>)}
      <button className={safeIndex === review.questions.length ? 'active' : ''} aria-current={safeIndex === review.questions.length ? 'step' : undefined} onClick={() => onNavigate(review.questions.length)}>Summary</button>
    </nav>
    <section className="review-completed-item review-result-page" aria-live="polite">
      <p className="review-progress">{progress}</p><h2>{prompt}</h2>
      {editing ? <>
        <label className="review-revision-editor">Revise your response<textarea value={draftText} onChange={event => onDraftChange(event.target.value)} rows={8} maxLength={6000} /></label>
        <p className="review-input-help">Your saved response and feedback stay unchanged until the revision is successfully reviewed and saved.</p>
        <div className="review-previous-feedback"><ChapterReviewFeedback submittedText={submittedText} feedback={feedback} onPreviewPage={onPreviewPage} /></div>
        <div className="practice-actions"><button className="text-button" disabled={busy} onClick={onCancelRevision}>Cancel revision</button></div>
      </> : <>
        <ChapterReviewFeedback submittedText={submittedText} feedback={feedback} onPreviewPage={onPreviewPage}
          onExplain={question ? (onExplainQuestion ? () => onExplainQuestion(question.id) : undefined) : onExplainSummary}
          explaining={explainingId === (question?.id ?? 'summary')} />
        <button className="text-button review-revise-action" onClick={onBeginRevision}>Revise response</button>
      </>}
    </section>
    <div className="review-result-pagination">
      <button className="secondary-button" disabled={safeIndex === 0 || busy} onClick={() => onNavigate(safeIndex - 1)}>Previous</button>
      <span aria-live="polite">{safeIndex + 1} of {total}</span>
      <button className="secondary-button" disabled={safeIndex === total - 1 || busy} onClick={() => onNavigate(safeIndex + 1)}>Next</button>
    </div>
    {review.batchFailure && <p className="inline-error" role="alert">{review.batchFailure}</p>}
    <footer className="review-completed-actions">
      <button className="secondary-button" onClick={onContents}>Back to contents</button>
      {onRetrySave ? <button className="primary" disabled={busy} onClick={onRetrySave}>{busy ? 'Saving…' : 'Retry saving'}</button>
        : changedCount > 0 ? <button className="primary" disabled={busy} onClick={onSubmitRevisions}>{busy ? 'Reviewing revisions…' : `Submit revisions (${changedCount})`}</button>
          : <button className="primary" disabled={busy} onClick={onContinue}>{review.status === 'needsrevisit' ? 'Continue anyway' : 'Continue reading'}</button>}
    </footer>
  </main>
}
