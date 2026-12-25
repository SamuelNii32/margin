import type { BookDetail } from '../types'
import { orderedVocabularySections, sectionOptionLabel, type VocabularyScopeSelection } from '../vocabularyScope'

interface Props {
  book: BookDetail
  idPrefix: string
  value: VocabularyScopeSelection
  onChange: (value: VocabularyScopeSelection) => void
  legend?: string
}

export function VocabularyScopeControls({ book, idPrefix, value, onChange, legend = 'Saved vocabulary scope' }: Props) {
  const sections = orderedVocabularySections(book)
  const updateMode = (mode: VocabularyScopeSelection['mode']) => {
    const first = sections[0]?.id ?? ''
    onChange({
      mode,
      sectionId: value.sectionId || first,
      startSectionId: value.startSectionId || first,
      endSectionId: value.endSectionId || first,
    })
  }
  return <fieldset className="vocabulary-scope-controls">
    <legend>{legend}</legend>
    <div className="vocabulary-scope-modes">
      <label><input type="radio" name={`${idPrefix}-mode`} checked={value.mode === 'all'} onChange={() => updateMode('all')} />All saved vocabulary in this book</label>
      <label><input type="radio" name={`${idPrefix}-mode`} checked={value.mode === 'section'} disabled={sections.length === 0} onChange={() => updateMode('section')} />One section</label>
      <label><input type="radio" name={`${idPrefix}-mode`} checked={value.mode === 'range'} disabled={sections.length === 0} onChange={() => updateMode('range')} />Section range</label>
    </div>
    {value.mode === 'section' && <label className="vocabulary-scope-select" htmlFor={`${idPrefix}-section`}><span>Section</span><select id={`${idPrefix}-section`} value={value.sectionId} onChange={event => onChange({ ...value, sectionId: event.target.value })}>
      <option value="">Choose a section</option>{sections.map(section => <option key={section.id} value={section.id}>{sectionOptionLabel(section)}</option>)}
    </select></label>}
    {value.mode === 'range' && <div className="vocabulary-range-selects">
      <label htmlFor={`${idPrefix}-from`}><span>From</span><select id={`${idPrefix}-from`} value={value.startSectionId} onChange={event => onChange({ ...value, startSectionId: event.target.value })}>
        <option value="">Choose the first section</option>{sections.map(section => <option key={section.id} value={section.id}>{sectionOptionLabel(section)}</option>)}
      </select></label>
      <label htmlFor={`${idPrefix}-through`}><span>Through</span><select id={`${idPrefix}-through`} value={value.endSectionId} onChange={event => onChange({ ...value, endSectionId: event.target.value })}>
        <option value="">Choose the last section</option>{sections.map(section => <option key={section.id} value={section.id}>{sectionOptionLabel(section)}</option>)}
      </select></label>
    </div>}
  </fieldset>
}
