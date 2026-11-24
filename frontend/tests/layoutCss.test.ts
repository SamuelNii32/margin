import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const css = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')

test('reader source markers and long source text stay inside responsive columns', () => {
  assert.match(css, /\.paragraph-wrap\s*\{[^}]*grid-template-columns:\s*minmax\(0,\s*720px\)\s+64px/s)
  assert.match(css, /@media \(min-width:\s*1188px\)[\s\S]*\.reader-screen\.vocabulary-side-open \.reading-column\s*\{[^}]*width:\s*var\(--reader-wide-content\)[^}]*margin-left:\s*max\(32px,/s)
  assert.match(css, /@media \(min-width:\s*1188px\)[\s\S]*\.reader-screen\.vocabulary-side-open \.paragraph-wrap\s*\{[^}]*var\(--reader-wide-text\)[^}]*var\(--reader-source-width\)[^}]*gap:\s*var\(--reader-source-gap\)/s)
  assert.doesNotMatch(css, /@media \(min-width:\s*1188px\)\s*\{\s*\.reading-column/)
  assert.match(css, /\.paragraph-wrap p\s*\{[^}]*overflow-wrap:\s*anywhere/s)
  assert.doesNotMatch(css, /body\s*\{[^}]*overflow-x:\s*hidden/s)
})

test('reader toolbar has a breakpoint independent of vocabulary presentation', () => {
  assert.match(css, /@media \(max-width:\s*760px\)[\s\S]*\.reader-header\s*\{[^}]*height:\s*64px/s)
  assert.match(css, /@media \(max-width:\s*760px\)[\s\S]*\.reader-controls button\s*\{[^}]*display:\s*none/s)
})

test('PDF stage is a bounded two-axis touch scroll region', () => {
  assert.match(css, /\.pdf-modal\s*\{[^}]*grid-template-rows:\s*64px\s+minmax\(0,\s*1fr\)/s)
  assert.match(css, /\.pdf-stage\s*\{[^}]*min-height:\s*0[^}]*overflow:\s*auto[^}]*touch-action:\s*pan-x pan-y/s)
})

test('chapter confirmation actions remain reachable at desktop and phone widths', () => {
  assert.match(css, /\.confirmation-toolbar\s*\{[^}]*position:\s*sticky[^}]*top:\s*76px[^}]*z-index:\s*4/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.confirmation-toolbar\s*\{[^}]*top:\s*62px[^}]*flex-direction:\s*column/s)
  assert.match(css, /\.confirmation-actions\s*\{[^}]*display:\s*flex/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.confirmation-actions\s*\{[^}]*flex-direction:\s*column[^}]*width:\s*100%/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.confirmation-actions \.primary\s*\{[^}]*width:\s*100%/s)
})

test('book contents use compact bounded rows on desktop and phone', () => {
  assert.match(css, /\.overview\s*\{[^}]*width:\s*min\(820px,/s)
  assert.match(css, /\.contents-row\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\) auto/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.overview\s*\{[^}]*width:\s*calc\(100% - 28px\)/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.contents-row\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\) auto/s)
  assert.doesNotMatch(css, /\.contents-number/)
})

test('shared screens use complete design tokens and a centered navigation pattern', () => {
  for (const token of ['--surface', '--accent', '--danger', '--sans']) assert.match(css, new RegExp(`${token}:`))
  assert.match(css, /\.auth-shell\s*\{[^}]*place-items:\s*center/s)
  assert.match(css, /\.auth-card\s*\{[^}]*width:\s*min\(430px, 100%\)/s)
  assert.match(css, /\.overview-header\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\) auto minmax\(0, 1fr\)/s)
  assert.match(css, /\.contents-choice-actions[\s\S]*flex-wrap:\s*wrap/s)
})

test('shared interaction styling stays compact and divider-led', () => {
  assert.match(css, /\.primary, \.secondary-button, \.read-button\s*\{[^}]*border-radius:\s*5px/s)
  assert.match(css, /\.field input, \.field select\s*\{[^}]*border-radius:\s*5px/s)
  assert.doesNotMatch(css, /radial-gradient|linear-gradient/)
  assert.match(css, /\.book-list\s*\{[^}]*border-top:\s*1px solid var\(--line\)/s)
  assert.match(css, /\.book-row\s*\{[^}]*border-bottom:\s*1px solid var\(--line\)/s)
  assert.match(css, /\.written-review-response, \.written-review-assessment\s*\{[^}]*border:\s*1px solid var\(--line\)[^}]*border-radius:\s*5px/s)
  assert.match(css, /\.written-review-assessment-row\s*\{[^}]*border-bottom:\s*1px solid var\(--line\)/s)
  assert.match(css, /\.written-results-table tr\s*\{[^}]*border-bottom:\s*1px solid var\(--line\)/s)
})

test('phone layouts keep primary actions reachable without hiding overflow', () => {
  assert.match(css, /\.explain-selection\s*\{[^}]*max-width:\s*calc\(100vw - 24px\)[^}]*overflow-wrap:\s*anywhere/s)
  assert.match(css, /\.mobile-selection-text\s*\{[^}]*min-width:\s*0[^}]*overflow-wrap:\s*anywhere/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.upload-card \.primary\s*\{[^}]*width:\s*100%[^}]*min-height:\s*44px/s)
  assert.match(css, /@media \(max-width:\s*599\.98px\)[\s\S]*\.sticky-save\s*\{[^}]*flex-direction:\s*column/s)
  assert.match(css, /@media \(max-width:\s*420px\)[\s\S]*\.book-row\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\)/s)
  assert.match(css, /@media \(max-width:\s*420px\)[\s\S]*\.practice-actions\s*\{[^}]*flex-direction:\s*column/s)
  assert.match(css, /\.review-header\s*\{[^}]*display:\s*grid/s)
  assert.match(css, /\.review-header \.text-button\s*\{[^}]*justify-self:\s*start[^}]*min-height:\s*40px/s)
  assert.doesNotMatch(css, /body\s*\{[^}]*overflow-x:\s*hidden/s)
})

test('keyboard focus is visible on multiline writing fields', () => {
  assert.match(css, /textarea:focus-visible\s*\{[^}]*outline:\s*3px solid/s)
})
