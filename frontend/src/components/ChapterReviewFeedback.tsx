import { Fragment } from 'react'
import type { ChapterReviewFeedback as Feedback } from '../types'

interface Props {
  submittedText: string | null
  feedback: Feedback | null
  onPreviewPage: (page: number) => void
  onExplain?: () => void
  explaining?: boolean
}

export function ChapterReviewFeedback({ submittedText, feedback, onPreviewPage, onExplain, explaining }: Props) {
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
        {feedback.explanation ? <div className="review-feedback-explanation"><h4>Explanation of this feedback</h4><p>{feedback.explanation}</p></div> : onExplain && <button className="text-button review-explain-action" disabled={explaining} onClick={onExplain}>{explaining ? 'Explaining…' : 'Explain this feedback'}</button>}
        <div className="review-writing-feedback">
          {feedback.writing.isStructured && feedback.writing.spelling.length > 0 && <section><h4>Spelling</h4><ul className="review-correction-list">{feedback.writing.spelling.map((item, index) => <li key={`${item.original}:${index}`}><span>{item.original}</span><span aria-hidden="true">→</span><span className="sr-only">Correction: </span><strong>{item.correction}</strong></li>)}</ul></section>}
          <section><h4>{feedback.writing.isStructured ? 'Grammar' : 'Writing feedback'}</h4><p>{feedback.writing.grammar}</p></section>
          {feedback.writing.isStructured && feedback.writing.unclearWording.length > 0 && <section><h4>Unclear wording</h4><ul className="review-suggestion-list">{feedback.writing.unclearWording.map((item, index) => <li key={`${item.original}:${index}`}><p><strong>{item.original}</strong></p><p><span>Suggested interpretation: </span>{item.suggestion}</p></li>)}</ul></section>}
        </div>
        {feedback.sourcePages.length > 0 && <p className="review-source"><span>Source: </span>{feedback.sourcePages.map((page, index) => <Fragment key={page}>{index > 0 && <span className="review-source-separator" aria-hidden="true"> · </span>}<button className="source-page" onClick={() => onPreviewPage(page)} aria-label={`Preview original PDF page ${page}`}>PDF p. {page}</button></Fragment>)}</p>}
      </> : <p>Saved feedback is unavailable.</p>}
    </section>
  </div>
}
