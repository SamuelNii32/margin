import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { contentsUiCopy } from '../src/contentsUi.ts'

const overview = readFileSync(new URL('../src/components/BookOverview.tsx', import.meta.url), 'utf8')
const api = readFileSync(new URL('../src/api.ts', import.meta.url), 'utf8')

test('first confirmation and later edits use distinct contents actions', () => {
  assert.deepEqual(contentsUiCopy(false), {
    editorHeading: 'Review chapters',
    saveAction: 'Use these chapters',
  })
  assert.deepEqual(contentsUiCopy(true), {
    editorHeading: 'Edit contents',
    saveAction: 'Save changes',
  })
  assert.match(overview, /book\.status === 'ready' && !contentsConfirmed && !editing[\s\S]*Review chapters[\s\S]*Read full book/)
  assert.match(overview, /!editing \? !contentsConfirmed \? null/)
  assert.doesNotMatch(overview, /Readable fallback|Contents not confirmed|Unsaved proposal/)
  assert.match(overview, /\(editing \|\| contentsConfirmed\) && <button className="contents-edit"[\s\S]*\{editing \? 'Cancel' : 'Edit contents'\}/)
  assert.doesNotMatch(overview, /Reading map|Adjust reading map|Save reading map/)
})

test('cancel and failed saves retain the proposal while saved contents remain separate', () => {
  const cancel = overview.match(/const cancelEditing = \(\) => \{([^}]*)\}/)?.[1] ?? ''
  const failedSave = overview.match(/catch \(reason\) \{ setError\(reason instanceof Error \? reason\.message : 'Could not save contents\. Your proposed changes are still here for retry\.'\) \}/)?.[0] ?? ''
  assert.match(cancel, /setEditing\(false\)/)
  assert.doesNotMatch(cancel, /setBook|setBoundaries|replaceChapters/)
  assert.ok(failedSave)
  assert.doesNotMatch(failedSave, /setBook|setBoundaries|setEditing/)
  assert.match(overview, /if \(!draftInitialized \|\| switchingToOrdinaryEdit\)/)
  assert.match(overview, /if \(!switchingToOrdinaryEdit && \(candidatesLoaded \|\| loadingCandidates\)\) return/)
})

test('proposal keeps correction and source-checking controls available', () => {
  assert.match(overview, />Proposed contents</)
  assert.match(overview, />Title<\/span><input/)
  assert.match(overview, />Classification<\/span><select/)
  assert.match(overview, />Preview page<\/button>/)
  assert.match(overview, />Move or add a boundary manually</)
})

test('compact confirmation presents the included reading structure', () => {
  assert.match(overview, /const \[adjusting, setAdjusting\] = useState\(false\)/)
  assert.match(overview, /setEditing\(true\); setAdjusting\(false\)/)
  assert.match(overview, /!adjusting \? <section className="compact-confirmation"[\s\S]*<h3 id="included-chapters-heading">Confirm contents<\/h3>/)
  assert.match(overview, /<details className="matter-group"><summary>Opening pages/)
  assert.match(overview, /<details className="matter-group additional-material"><summary>Additional material/)
  assert.match(overview, /draftIntroductions[\s\S]*introduction-list[\s\S]*draftGroups/)
  assert.match(overview, /setAdjusting\(true\)\}>Adjust chapters/)
  assert.match(overview, /setAdjusting\(false\)\}>Review included chapters/)
  assert.match(overview, /replaceChapters\(bookId, sortedBoundaries\.map\([\s\S]*setBook\(updated\); setEditing\(false\)/)
  assert.match(overview, /couldn’t reliably detect chapters\.[\s\S]*Read full book[\s\S]*Create reading sections[\s\S]*Set chapters manually/)
})

test('saved and proposed contents use actual structural data without invented numbering', () => {
  assert.match(overview, /function groupContents<[\s\S]*entry\.kind === 'part'/)
  assert.match(overview, /function entryDisplayTitle[\s\S]*Title unavailable/)
  assert.doesNotMatch(overview, /chapterDisplayTitle|draftChapterNumbers|savedChapterNumbers|contents-number/)
  assert.match(overview, /savedIntroductions[\s\S]*savedGroups[\s\S]*savedAdditionalMaterial/)
  assert.match(overview, /section-title-action[\s\S]*onRead\(book, group\.section!, 'chapter'\)/)
  assert.doesNotMatch(overview, />Read section</)
  assert.doesNotMatch(overview, /Sample Book|Sample Author|20 chapters/)
})

test('confirmation action is rendered before the long candidate editor', () => {
  const actionPosition = overview.indexOf('contentsCopy.saveAction')
  const candidatesPosition = overview.indexOf('className="candidate-list"')
  assert.ok(actionPosition > 0)
  assert.ok(candidatesPosition > actionPosition)
  assert.match(overview, /className="confirmation-actions"[\s\S]*className="primary"[\s\S]*contentsCopy\.saveAction/)
})

test('re-detection creates a fresh draft only from recommended candidates', () => {
  assert.match(overview, /function candidateBoundaries[\s\S]*filter\(item => item\.recommended\)[\s\S]*suggestedKind/)
  assert.match(overview, /const beginRedetection = async \(\) => \{[\s\S]*setCandidates\(\[\]\); setBoundaries\(\[\]\)[\s\S]*await loadCandidates\(true\)/)
  assert.match(overview, /if \(initializeFromDetection\) setBoundaries\(candidateBoundaries\(detected\)\)/)
  assert.match(overview, /<summary>More<\/summary>[\s\S]*>Detect again<\/button>/)
  assert.match(overview, /Look for chapters again\.<\/strong> Your saved contents stay unchanged until you save a replacement\./)
  const redetection = overview.match(/const beginRedetection = async \(\) => \{([\s\S]*?)\n  \}/)?.[1] ?? ''
  assert.doesNotMatch(redetection, /book\.chapters|replaceChapters|useContinuousReading/)
})

test('cancel keeps persisted contents and continuous replacement requires explicit confirmation', () => {
  const cancel = overview.match(/const cancelEditing = \(\) => \{([^}]*)\}/)?.[1] ?? ''
  assert.doesNotMatch(cancel, /setBook|replaceChapters|useContinuousReading/)
  assert.match(overview, />Read full book<\/button>[\s\S]*Replace the saved chapter structure with one Full book section\?[\s\S]*saved reading position will be kept/)
  assert.match(overview, />Keep saved contents<\/button>[\s\S]*Replace with continuous reading/)
  assert.match(overview, /noReliableDetectedChapters[\s\S]*Read full book[\s\S]*Create reading sections[\s\S]*Set chapters manually/)
})

test('reading-section proposal remains unsaved until explicitly confirmed', () => {
  assert.match(api, /getReadingSectionProposal[\s\S]*reading-section-proposal/)
  assert.match(overview, /setSectionProposal\(proposal\); setDraftMode\('sections'\)/)
  assert.match(overview, /Margin can divide this book into shorter reading sections\. These are not the author’s chapters\./)
  assert.match(overview, /About \{section\.approximateWordCount\.toLocaleString\(\)\} words · PDF pages/)
  assert.match(overview, /'Use these sections'/)
  assert.match(overview, /replaceChapters\(bookId, sectionProposal\.map[\s\S]*'appCreated'\)/)
  const create = overview.match(/const createReadingSections = async \(\) => \{([\s\S]*?)\n  \}/)?.[1] ?? ''
  assert.doesNotMatch(create, /replaceChapters|useContinuousReading|setBook/)
})

test('continuous-reading success uses returned detail while failure preserves the saved book and remains retryable', () => {
  assert.match(api, /useContinuousReading[\s\S]*continuous-reading[\s\S]*method: 'PUT'/)
  assert.match(overview, /const updated = await useContinuousReading\(bookId\)[\s\S]*setBook\(updated\); setEditing\(false\)/)
  const failure = overview.match(/catch \(reason\) \{\n      setContinuousFailed\(true\)([\s\S]*?)\n    \} finally/)?.[1] ?? ''
  assert.match(failure, /setError/)
  assert.doesNotMatch(failure, /setBook|setEditing\(false\)|setBoundaries/)
  assert.match(overview, /continuousFailed \? 'Try again' : 'Replace with continuous reading'/)
})
