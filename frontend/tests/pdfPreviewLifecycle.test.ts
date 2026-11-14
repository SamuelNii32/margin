import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const preview = readFileSync(new URL('../src/components/PdfPreview.tsx', import.meta.url), 'utf8')
const css = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8')
const api = readFileSync(new URL('../src/api.ts', import.meta.url), 'utf8')

test('PDF page loading stays inside the continuously mounted opaque modal', () => {
  assert.match(preview, /<Document[^>]*suspense=\{false\}/s)
  assert.match(preview, /<Page[^>]*suspense=\{false\}[^>]*loading=/s)
  assert.match(preview, /error=\{<p className="pdf-message error">Page \{page\} could not be displayed\.<\/p>\}/s)
  assert.match(css, /\.pdf-modal\s*\{[^}]*position:\s*fixed[^}]*inset:\s*0[^}]*background:\s*#252a27/s)
})

test('page changes use functional state and remount only the requested PDF page', () => {
  assert.match(preview, /setPage\(current\s*=>\s*normalizePdfPage\(current\s*\+\s*delta/s)
  assert.match(preview, /<Page\s+key=\{page\}/s)
})

test('PDF.js receives refreshed bearer headers without putting tokens in the URL', () => {
  assert.match(preview, /pdfFileSource\(bookId\)\.then/)
  assert.match(preview, /subscribeAccessToken\(loadSource\)/)
  assert.match(preview, /<Document file=\{pdfSource\}/)
  assert.match(api, /pdfFileSource = async \(bookId: string\) => \(\{ url: pdfFileUrl\(bookId\), httpHeaders: await getAuthorizationHeaders\(\) \}\)/)
  assert.doesNotMatch(api, /pdfFileUrl[\s\S]*[?&](?:access_)?token=/)
})

test('PDF source failure does not expose a URL token or protected content', () => {
  assert.match(preview, /private PDF session could not be verified/)
  assert.doesNotMatch(preview, /access_token|refresh_token/)
})
