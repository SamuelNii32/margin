import type { VocabularyPracticeItem, VocabularyWrittenAttempt } from '../types'
import { writtenAssessmentOutcomes } from './WrittenFeedback'

interface Props {
  items: VocabularyPracticeItem[]
  onViewReview: (itemId: string) => void
}

const reviewAttempt = (item: VocabularyPracticeItem) => item.writtenAttempts
  .filter(attempt => attempt.status === 'ready' || attempt.status === 'couldntSave')
  .at(-1)

const needsRevision = (attempt: VocabularyWrittenAttempt) =>
  attempt.meaningUnderstood !== true || attempt.usageCorrect === false || attempt.grammarCorrect === false

function OutcomeCell({ label, icon, tone }: { label: string; icon: string; tone: string }) {
  return <span className={`written-results-outcome is-${tone}`}><span aria-hidden="true">{icon}</span>{label}</span>
}

export function WrittenPracticeResults({ items, onViewReview }: Props) {
  const assessed = items.map(item => ({ item, attempt: reviewAttempt(item) }))
  const reviewed = assessed.filter(value => value.attempt).length
  const revisionCount = assessed.filter(value => value.attempt && needsRevision(value.attempt)).length
  const skipped = items.filter(item => item.writtenSkipped).length

  return <section className="written-results" aria-label="Written practice assessments">
    <div className="written-results-counts" aria-label="Written practice summary">
      <span><strong>{reviewed}</strong> reviewed</span>
      <span><strong>{revisionCount}</strong> need revision</span>
      <span><strong>{skipped}</strong> skipped</span>
    </div>
    <div className="written-results-table-wrap">
      <table className="written-results-table">
        <thead><tr><th scope="col">Word</th><th scope="col">Meaning</th><th scope="col">Usage</th><th scope="col">Grammar</th><th scope="col"><span className="sr-only">Review</span></th></tr></thead>
        <tbody>{assessed.map(({ item, attempt }) => {
          const outcomes = attempt ? writtenAssessmentOutcomes(attempt) : undefined
          const state = item.writtenSkipped ? 'Skipped' : 'Unassessed'
          return <tr key={item.id}>
            <th scope="row">{item.selectedText}</th>
            {attempt ? <>
              <td data-label="Meaning"><OutcomeCell {...outcomes!.meaning} /></td>
              <td data-label="Usage"><OutcomeCell {...outcomes!.usage} /></td>
              <td data-label="Grammar"><OutcomeCell {...outcomes!.grammar} /></td>
              <td className="written-results-review"><button type="button" className="text-button" onClick={() => onViewReview(item.id)}>View review <span aria-hidden="true">→</span></button></td>
            </> : <td className="written-results-state" colSpan={4}><span aria-hidden="true">{item.writtenSkipped ? '—' : '○'}</span>{state}</td>}
          </tr>
        })}</tbody>
      </table>
    </div>
    <div className="written-results-mobile">{assessed.map(({ item, attempt }) => {
      const outcomes = attempt ? writtenAssessmentOutcomes(attempt) : undefined
      return <article key={item.id} className="written-results-mobile-row">
        <header><h2>{item.selectedText}</h2>{attempt && <button type="button" className="text-button" onClick={() => onViewReview(item.id)}>View review <span aria-hidden="true">→</span></button>}</header>
        {attempt ? <dl>
          <div><dt>Meaning</dt><dd><OutcomeCell {...outcomes!.meaning} /></dd></div>
          <div><dt>Usage</dt><dd><OutcomeCell {...outcomes!.usage} /></dd></div>
          <div><dt>Grammar</dt><dd><OutcomeCell {...outcomes!.grammar} /></dd></div>
        </dl> : <p className="written-results-state"><span aria-hidden="true">{item.writtenSkipped ? '—' : '○'}</span>{item.writtenSkipped ? 'Skipped' : 'Unassessed'}</p>}
      </article>
    })}</div>
    <p className="written-results-help">Open a word to compare your response with Margin’s review.</p>
  </section>
}
