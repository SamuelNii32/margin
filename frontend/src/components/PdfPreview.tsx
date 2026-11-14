import { useEffect, useRef, useState } from 'react'
import { Document, Page, pdfjs } from 'react-pdf'
import { pdfFileSource } from '../api'
import { normalizePdfPage } from '../pdfNavigation'
import { subscribeAccessToken } from '../auth'
import 'react-pdf/dist/Page/AnnotationLayer.css'
import 'react-pdf/dist/Page/TextLayer.css'

pdfjs.GlobalWorkerOptions.workerSrc = new URL('pdfjs-dist/build/pdf.worker.min.mjs', import.meta.url).toString()

interface Props { bookId: string; initialPage: number; onClose: () => void }

export default function PdfPreview({ bookId, initialPage, onClose }: Props) {
  const [page, setPage] = useState(initialPage)
  const [pageInput, setPageInput] = useState(String(initialPage))
  const [pageCount, setPageCount] = useState(0)
  const [width, setWidth] = useState(760)
  const container = useRef<HTMLDivElement>(null)
  const [pdfSource, setPdfSource] = useState<Awaited<ReturnType<typeof pdfFileSource>> | null>(null)
  const [sourceError, setSourceError] = useState('')

  useEffect(() => {
    let active = true
    const loadSource = () => {
      setSourceError('')
      void pdfFileSource(bookId).then(source => { if (active) setPdfSource(source) })
        .catch(() => { if (active) { setPdfSource(null); setSourceError('The private PDF session could not be verified. Try again when connected.') } })
    }
    loadSource()
    const unsubscribe = subscribeAccessToken(loadSource)
    return () => { active = false; unsubscribe() }
  }, [bookId])

  useEffect(() => {
    const scrollY = window.scrollY
    const previous = { overflow: document.body.style.overflow, position: document.body.style.position, top: document.body.style.top, width: document.body.style.width }
    Object.assign(document.body.style, { overflow: 'hidden', position: 'fixed', top: `-${scrollY}px`, width: '100%' })
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onClose() }
    window.addEventListener('keydown', onKey)
    return () => {
      Object.assign(document.body.style, previous)
      window.scrollTo(0, scrollY)
      window.removeEventListener('keydown', onKey)
    }
  }, [onClose])

  useEffect(() => {
    if (!container.current) return
    const observer = new ResizeObserver(([entry]) => setWidth(Math.max(260, Math.min(900, entry.contentRect.width - 32))))
    observer.observe(container.current)
    return () => observer.disconnect()
  }, [])

  useEffect(() => {
    setPageInput(String(page))
    container.current?.scrollTo({ top: 0, left: 0 })
  }, [page])

  const goTo = (value: number) => {
    const next = normalizePdfPage(value, pageCount || undefined)
    setPage(next)
  }

  const moveBy = (delta: number) => setPage(current => normalizePdfPage(current + delta, pageCount || undefined))

  return <div className="pdf-modal" role="dialog" aria-modal="true" aria-label={`Original PDF, page ${page}`}>
    <header className="pdf-toolbar">
      <div><strong>Original PDF</strong><span>Source preview</span></div>
      <div className="pdf-pagination">
        <button onClick={() => moveBy(-1)} disabled={page <= 1} aria-label="Previous PDF page">← <span>Previous</span></button>
        <form onSubmit={event => { event.preventDefault(); goTo(Number(pageInput)) }}>
          <span>Page</span><label><span className="sr-only">PDF page</span><input inputMode="numeric" value={pageInput} onChange={event => setPageInput(event.target.value)} /></label>
          <span>of {pageCount || '…'}</span>
        </form>
        <button onClick={() => moveBy(1)} disabled={pageCount > 0 && page >= pageCount} aria-label="Next PDF page"><span>Next</span> →</button>
      </div>
      <button className="pdf-close" onClick={onClose} aria-label="Close original PDF preview">Close ×</button>
    </header>
    <div className="pdf-stage" ref={container} tabIndex={0} aria-label={`Page ${page} of ${pageCount || 'unknown'}. Scroll to explore this page; use Previous and Next to change pages.`}>
      {sourceError ? <p className="pdf-message error">{sourceError}</p> : !pdfSource && <p className="pdf-message">Loading private PDF…</p>}
      <p className="pdf-scroll-hint">Scroll to explore this page · Previous and Next change pages</p>
      <Document file={pdfSource} suspense={false} loading={<p className="pdf-message">Loading source PDF…</p>} error={<p className="pdf-message error">The source PDF could not be displayed.</p>} onLoadSuccess={({ numPages }) => { setPageCount(numPages); setPage(current => normalizePdfPage(current, numPages)) }}>
        <Page key={page} pageNumber={page} width={width} suspense={false} loading={<p className="pdf-message">Loading page {page}…</p>} error={<p className="pdf-message error">Page {page} could not be displayed.</p>} renderAnnotationLayer renderTextLayer />
      </Document>
    </div>
  </div>
}
