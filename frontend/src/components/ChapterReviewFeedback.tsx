import { Fragment } from 'react'
import type { ChapterReviewFeedback as Feedback } from '../types'

interface Props {
  submittedText: string | null
  feedback: Feedback | null
  onPreviewPage: (page: number) => void
}

export function ChapterReviewFeedback({ submittedText, feedback, onPreviewPage }: Props) {
  return <div className="chapter-review-response">
    <section className="review-writing-card" aria-label="Your submitted response">
      <h3>You wrote</h3>
      <p>{submittedText || 'No submitted response was saved.'}</p>
    </section>
    <section className="review-feedback-card" aria-label="Margin’s saved feedback">
      <h3>Margin’s feedback</h3>
      {feedback ? <>
        <h4>{feedback.status === 'understood' ? 'Understanding' : 'Understanding · revisit this idea'}</h4>
        <p>{feedback.understandingFeedback}</p>
        <h4>Grammar</h4>
        <p>{feedback.grammarFeedback}</p>
        {feedback.sourcePages.length > 0 && <p className="review-source"><span>Source: </span>{feedback.sourcePages.map((page, index) => <Fragment key={page}>{index > 0 && <span className="review-source-separator" aria-hidden="true"> · </span>}<button className="source-page" onClick={() => onPreviewPage(page)} aria-label={`Preview original PDF page ${page}`}>PDF p. {page}</button></Fragment>)}</p>}
      </> : <p>Saved feedback is unavailable.</p>}
    </section>
  </div>
}
