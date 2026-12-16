import { Fragment, useEffect, useRef, useState } from 'react'
import type { ChapterReviewFeedback as Feedback } from '../types'
import { arrangeWritingCorrections, type CategorizedCorrection } from '../chapterReviewCorrections'

interface Props {
  submittedText: string | null
  feedback: Feedback | null
  onPreviewPage: (page: number) => void
  onExplain?: () => void
  explaining?: boolean
}

export function ChapterReviewFeedback({ submittedText, feedback, onPreviewPage, onExplain, explaining }: Props) {
  const [openCorrection, setOpenCorrection] = useState<string | null>(null)
  const triggerRefs = useRef(new Map<string, HTMLButtonElement>())
  const corrections = feedback && submittedText
    ? arrangeWritingCorrections(submittedText, feedback.writing.spelling, feedback.writing.grammarCorrections ?? [])
    : { segments: [{ text: submittedText || 'No submitted response was saved.' }], unanchored: [] }
  const closeCorrection = (restoreFocus = true) => {
    if (restoreFocus && openCorrection) triggerRefs.current.get(openCorrection)?.focus({ preventScroll: true })
    setOpenCorrection(null)
  }
  useEffect(() => {
    if (!openCorrection) return
    const onKeyDown = (event: KeyboardEvent) => { if (event.key === 'Escape') { event.preventDefault(); closeCorrection() } }
    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [openCorrection])
  useEffect(() => { setOpenCorrection(null) }, [submittedText, feedback])
  const outcome = feedback?.status === 'understood'
    ? { icon: '✓', label: 'Understood', className: 'understood' }
    : feedback?.status === 'partially_understood'
      ? { icon: '◐', label: 'Partially understood', className: 'partial' }
      : { icon: '!', label: 'Needs revision', className: 'needs-revision' }
  const writingAvailability = feedback?.writing.availability ?? 'available'
  const grammarFeedbackAvailable = feedback?.writing.grammarFeedbackAvailable ?? Boolean(feedback?.writing.grammar)
  return <div className="chapter-review-response">
    <section className="review-writing-card" aria-label="Your submitted response">
      <h3>You wrote</h3>
      <p className="review-annotated-response">{corrections.segments.map((segment, index) => segment.correction
        ? <CorrectionMark key={segment.correction.key} correction={segment.correction} open={openCorrection === segment.correction.key}
          setTrigger={element => element ? triggerRefs.current.set(segment.correction!.key, element) : triggerRefs.current.delete(segment.correction!.key)}
          onToggle={() => setOpenCorrection(value => value === segment.correction!.key ? null : segment.correction!.key)} onClose={() => closeCorrection()} />
        : <Fragment key={`text-${index}`}>{segment.text}</Fragment>)}</p>
      {corrections.unanchored.length > 0 && <section className="review-unanchored-corrections" aria-label="Writing corrections not marked in the response">
        <h4>Writing corrections</h4>
        <p>These corrections could not be marked reliably in the saved response.</p>
        <CorrectionList corrections={corrections.unanchored} />
      </section>}
    </section>
    <section className="review-feedback-card" aria-label="Margin’s saved feedback">
      <h3>Margin’s feedback</h3>
      {feedback ? <>
        <div className={`review-assessment ${outcome.className}`}><h4><span className="review-outcome-icon" aria-hidden="true">{outcome.icon}</span><span>Understanding · {outcome.label}</span></h4><p>{feedback.understandingFeedback}</p></div>
        {feedback.explanation ? <div className="review-feedback-explanation"><h4>Explanation of this feedback</h4><p>{feedback.explanation}</p></div> : onExplain && <button className="text-button review-explain-action" disabled={explaining} onClick={onExplain}>{explaining ? 'Explaining…' : 'Explain this feedback'}</button>}
        <div className="review-writing-feedback">
          {writingAvailability === 'unavailable' && <p className="review-writing-availability" role="status">Writing feedback was unavailable for this assessment. Your understanding result and sources are still saved.</p>}
          {writingAvailability === 'partial' && <p className="review-writing-availability" role="status">Some writing feedback was unavailable. The validated feedback is shown below.</p>}
          {grammarFeedbackAvailable && feedback.writing.grammar && <section><h4>{feedback.writing.isStructured ? 'Grammar' : 'Writing feedback'}</h4><p>{feedback.writing.grammar}</p></section>}
          {feedback.writing.isStructured && feedback.writing.unclearWording.length > 0 && <section><h4>Unclear wording</h4><ul className="review-suggestion-list">{feedback.writing.unclearWording.map((item, index) => <li key={`${item.original}:${index}`}><p><strong>{item.original}</strong></p><p><span>Suggested interpretation: </span>{item.suggestion}</p></li>)}</ul></section>}
        </div>
        {feedback.sourcePages.length > 0 && <p className="review-source"><span>Source: </span>{feedback.sourcePages.map((page, index) => <Fragment key={page}>{index > 0 && <span className="review-source-separator" aria-hidden="true"> · </span>}<button className="source-page" onClick={() => onPreviewPage(page)} aria-label={`Preview original PDF page ${page}`}>PDF p. {page}</button></Fragment>)}</p>}
      </> : <p>Saved feedback is unavailable.</p>}
    </section>
  </div>
}

function CorrectionMark({ correction, open, setTrigger, onToggle, onClose }: { correction: CategorizedCorrection; open: boolean; setTrigger: (element: HTMLButtonElement | null) => void; onToggle: () => void; onClose: () => void }) {
  const category = correction.category === 'spelling' ? 'Spelling' : 'Grammar'
  return <span className="review-correction-anchor">
    <button ref={setTrigger} type="button" className={`review-inline-correction ${correction.category}`} aria-haspopup="dialog" aria-expanded={open}
      aria-label={`${category} correction for ${correction.original}`} onClick={onToggle}><span className="sr-only">{category}: </span>{correction.original}</button>
    {open && <span className="review-correction-popover" role="dialog" aria-label={`${category} correction`}>
      <span className="review-correction-popover-heading"><strong>{category}</strong><button type="button" className="icon-button" aria-label="Close correction" onClick={onClose}>×</button></span>
      <span className="review-correction-pair"><span>{correction.original}</span><span aria-hidden="true">→</span><strong>{correction.correction}</strong></span>
      <span>{correction.explanation}</span>
    </span>}
  </span>
}

function CorrectionList({ corrections }: { corrections: CategorizedCorrection[] }) {
  return <ul className="review-correction-list">{corrections.map(item => <li key={item.key}>
    <strong>{item.category === 'spelling' ? 'Spelling' : 'Grammar'}</strong>
    <span className="review-correction-pair"><span>{item.original}</span><span aria-hidden="true">→</span><strong>{item.correction}</strong></span>
    {item.explanation && <span>{item.explanation}</span>}
  </li>)}</ul>
}
