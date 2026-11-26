import type { Chapter, ChapterReview } from '../types'
import { ChapterReviewFeedback } from './ChapterReviewFeedback'

interface Props {
  chapter: Chapter
  review: ChapterReview
  onContents: () => void
  onContinue: () => void
  onPreviewPage: (page: number) => void
  onExplainQuestion?: (questionId: string) => void
  onExplainSummary?: () => void
  explainingId?: string | null
  onReviseQuestion?: (index: number) => void
  onReviseSummary?: () => void
}

export function CompletedChapterReview({ chapter, review, onContents, onContinue, onPreviewPage, onExplainQuestion, onExplainSummary, explainingId, onReviseQuestion, onReviseSummary }: Props) {
  return <main className="review-page review-completed-page">
    <nav className="review-navigation" aria-label="Completed review navigation">
      <button className="text-button" onClick={onContents}>Back to contents</button>
    </nav>
    <header className="review-completed-header">
      <p className="eyebrow">{chapter.title}</p>
      <h1>Completed review</h1>
      <p>Revisit your saved answers and Margin’s feedback. Viewing this review does not reassess your work.</p>
    </header>
    <div className="review-completed-list">
      {review.questions.map((question, index) => <section className="review-completed-item" key={question.id}>
        <p className="review-progress">Question {index + 1} of {review.questions.length}</p>
        <h2>{question.prompt}</h2>
        <ChapterReviewFeedback submittedText={question.submittedText} feedback={question.feedback} onPreviewPage={onPreviewPage} onExplain={onExplainQuestion ? () => onExplainQuestion(question.id) : undefined} explaining={explainingId === question.id} />
        {onReviseQuestion && <button className="text-button" onClick={() => onReviseQuestion(index)}>Revise response</button>}
      </section>)}
      <section className="review-completed-item review-completed-summary">
        <p className="review-progress">Summary</p>
        <h2>{review.summary.prompt}</h2>
        <ChapterReviewFeedback submittedText={review.summary.submittedText} feedback={review.summary.feedback} onPreviewPage={onPreviewPage} onExplain={onExplainSummary} explaining={explainingId === 'summary'} />
        {onReviseSummary && <button className="text-button" onClick={onReviseSummary}>Revise response</button>}
      </section>
    </div>
    <footer className="review-completed-actions">
      <button className="secondary-button" onClick={onContents}>Back to contents</button>
      <button className="primary" onClick={onContinue}>Continue reading</button>
    </footer>
  </main>
}
