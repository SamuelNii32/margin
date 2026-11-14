import { useId } from 'react'
import type { VocabularyWrittenAttempt } from '../types'

export type WrittenOutcome = { label: string; tone: 'positive' | 'partial' | 'needs' | 'neutral'; icon: string }

export const writtenAssessmentOutcomes = (attempt: VocabularyWrittenAttempt) => ({
  meaning: attempt.meaningUnderstood === true
    ? { label: 'Understood', tone: 'positive', icon: '✓' }
    : attempt.meaningUnderstood === null
      ? { label: 'Partly understood', tone: 'partial', icon: '◐' }
      : { label: 'Needs another look', tone: 'needs', icon: '!' },
  usage: attempt.usageCorrect === true
    ? { label: 'Fits the context', tone: 'positive', icon: '✓' }
    : attempt.usageCorrect === null
      ? { label: 'Not assessed', tone: 'neutral', icon: '—' }
      : { label: 'Needs revision', tone: 'needs', icon: '!' },
  grammar: attempt.grammarCorrect === true
    ? { label: 'Clear', tone: 'positive', icon: '✓' }
    : attempt.grammarCorrect === null
      ? { label: 'Not assessed', tone: 'neutral', icon: '—' }
      : { label: 'Suggestion', tone: 'partial', icon: '◐' },
} satisfies Record<string, WrittenOutcome>)

interface Props {
  attempt: VocabularyWrittenAttempt
  onRevise?: () => void
}

export function WrittenFeedback({ attempt, onRevise }: Props) {
  const id = useId()
  const outcomes = writtenAssessmentOutcomes(attempt)
  const rows = [
    { category: 'Meaning', outcome: outcomes.meaning, explanation: attempt.meaningFeedback },
    { category: 'Usage', outcome: outcomes.usage, explanation: attempt.usageFeedback },
    { category: 'Grammar', outcome: outcomes.grammar, explanation: attempt.grammarFeedback },
  ]

  return <div className="written-review-panels">
    <section className="written-review-response" aria-labelledby={`${id}-response`}>
      <header className="written-review-panel-header">
        <h2 id={`${id}-response`}>Your response</h2>
        <p>Submitted by you</p>
      </header>
      <div className="written-review-field"><h3>Meaning</h3><p>{attempt.meaningAnswer}</p></div>
      <div className="written-review-field"><h3>Your sentence</h3><p>{attempt.sentenceAnswer}</p></div>
      {onRevise && <button type="button" className="secondary-button written-review-revise" onClick={onRevise}>Revise response</button>}
    </section>

    <section className="written-review-assessment" aria-labelledby={`${id}-review`}>
      <header className="written-review-panel-header">
        <span className="written-review-accent" aria-hidden="true" />
        <h2 id={`${id}-review`}>Margin’s review</h2>
        <p>Feedback on your writing</p>
      </header>
      <div className="written-review-assessment-list">{rows.map(row => <div className="written-review-assessment-row" key={row.category}>
        <span className={`written-review-outcome-icon is-${row.outcome.tone}`} aria-hidden="true">{row.outcome.icon}</span>
        <div>
          <h3>{row.category} <span aria-hidden="true">·</span> <span>{row.outcome.label}</span></h3>
          <p>{row.explanation ?? 'No feedback was saved for this category.'}</p>
        </div>
      </div>)}</div>
      {attempt.suggestedCorrection && <section className="written-review-suggestion" aria-labelledby={`${id}-suggestion`}>
        <h3 id={`${id}-suggestion`}>Suggested revision</h3>
        <p>{attempt.suggestedCorrection}</p>
      </section>}
    </section>
  </div>
}
