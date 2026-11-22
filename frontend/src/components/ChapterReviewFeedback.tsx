import { Fragment } from 'react'
import type { ChapterReviewFeedback as Feedback } from '../types'

interface Props {
  submittedText: string | null
  feedback: Feedback | null
  onPreviewPage: (page: number) => void
}

export function ChapterReviewFeedback({ submittedText, feedback, onPreviewPage }: Props) {
  const outcome = feedback?.status === 'understood'
    ? { icon: '✓', label: 'Understood', className: 'understood' }
    : feedback?.status === 'partially_understood'
      ? { icon: '◐', label: 'Partially understood', className: 'partial' }
      : { icon: '!', label: 'Needs revision', className: 'needs-revision' }
  return <div className="chapter-review-response">
    <section className="review-writing-card" aria-label="Your submitted response">
      <h3>You wrote</h3>
      <p>{submittedText || 'No submitted response was saved.'}</p>
    </section>
    <section className="review-feedback-card" aria-label="Margin’s saved feedback">
      <h3>Margin’s feedback</h3>
      {feedback ? <>
        <div className={`review-assessment ${outcome.className}`}><h4><span className="review-outcome-icon" aria-hidden="true">{outcome.icon}</span><span>Understanding · {outcome.label}</span></h4><p>{feedback.understandingFeedback}</p></div>
        <div className="review-assessment"><h4>Grammar</h4><p>{feedback.grammarFeedback}</p></div>
        {feedback.sourcePages.length > 0 && <p className="review-source"><span>Source: </span>{feedback.sourcePages.map((page, index) => <Fragment key={page}>{index > 0 && <span className="review-source-separator" aria-hidden="true"> · </span>}<button className="source-page" onClick={() => onPreviewPage(page)} aria-label={`Preview original PDF page ${page}`}>PDF p. {page}</button></Fragment>)}</p>}
      </> : <p>Saved feedback is unavailable.</p>}
    </section>
  </div>
}
