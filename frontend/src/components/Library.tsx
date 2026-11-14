import { useCallback, useEffect, useState } from 'react'
import { listBooks, retryBook, uploadBook } from '../api'
import type { BookSummary } from '../types'
import { normalizeBookStatus } from '../bookStatus'

export function Library({ onOpen, onSignOut }: { onOpen: (bookId: string) => void; onSignOut?: () => void }) {
  const [books, setBooks] = useState<BookSummary[]>([])
  const [loading, setLoading] = useState(true)
  const [uploading, setUploading] = useState(false)
  const [error, setError] = useState('')
  const [title, setTitle] = useState('')
  const [file, setFile] = useState<File | null>(null)

  const refresh = useCallback(async () => {
    try { setBooks(await listBooks()); setError('') }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not load your books.') }
    finally { setLoading(false) }
  }, [])

  useEffect(() => { void refresh() }, [refresh])

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    if (!file) return
    setUploading(true); setError('')
    try {
      const book = await uploadBook(file, title)
      setFile(null); setTitle(''); await refresh(); onOpen(book.id)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The upload could not be processed.')
      await refresh()
    } finally { setUploading(false) }
  }

  const retry = async (id: string) => {
    setError('')
    try { await retryBook(id); await refresh() }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Retry failed.'); await refresh() }
  }

  return <div className="shell">
    <header className="site-header">
      <a className="brand" href="/" onClick={(event) => event.preventDefault()} aria-label="Margin home">Margin<span>.</span></a>
      <p>A quieter place to read and think.</p>
      {onSignOut && <button className="text-button" onClick={() => void onSignOut()}>Sign out</button>}
    </header>
    <main>
      <section className="library-intro">
        <p className="eyebrow">Your library</p>
        <h1>Read with room to think.</h1>
        <p>Bring a selectable-text nonfiction PDF. Margin turns it into comfortable, page-linked reading without changing the author’s words.</p>
      </section>

      <form className="upload-card" onSubmit={submit}>
        <div>
          <h2>Add a book</h2>
          <p>PDF · up to 50 MB and 800 pages</p>
        </div>
        <label className="file-picker">
          <span>{file ? file.name : 'Choose a PDF'}</span>
          <input type="file" accept="application/pdf,.pdf" onChange={(event) => setFile(event.target.files?.[0] ?? null)} required />
        </label>
        <label className="field">
          <span>Title <small>optional</small></span>
          <input value={title} maxLength={300} onChange={(event) => setTitle(event.target.value)} placeholder="Use the PDF filename" />
        </label>
        <button className="primary" disabled={!file || uploading}>{uploading ? 'Adding book…' : 'Add book'}</button>
      </form>

      {error && <div className="notice error" role="alert">{error}</div>}
      <section className="book-section" aria-labelledby="books-title">
        <div className="section-heading"><h2 id="books-title">My books</h2><span>{books.length}</span></div>
        {loading ? <p className="notice" role="status">Opening your library…</p> : books.length === 0 ?
          <div className="empty-state"><span className="book-mark">M</span><h3>Your shelf is ready.</h3><p>Add your first PDF above. A short selectable-text document is ideal for the first check.</p></div> :
          <div className="book-list">{books.map(book => <article className="book-row" key={book.id}>
            <div className="book-row-copy"><h3>{book.title}</h3><p><span>{book.originalFileName}</span>{book.pageCount ? <><span aria-hidden="true"> · </span><span>{book.pageCount} pages</span></> : null}</p><Status status={book.status} /></div>
            <div className="book-row-actions">{book.status === 'ready' && <button className="secondary-button" onClick={() => onOpen(book.id)} aria-label={`Resume ${book.title}`}>Resume</button>}</div>
            {book.status === 'failed' && <div className="failure"><p>{book.error}</p><button className="text-button" onClick={() => void retry(book.id)}>Try extraction again</button></div>}
          </article>)}</div>}
      </section>
    </main>
  </div>
}

function Status({ status }: { status?: unknown }) {
  const normalized = normalizeBookStatus(status)
  const presentation = {
    pending: { copy: 'Waiting', className: 'pending' },
    processing: { copy: 'Extracting text', className: 'processing' },
    ready: { copy: 'Ready to read', className: 'ready' },
    failed: { copy: 'Needs attention', className: 'failed' },
    unknown: { copy: 'Status unavailable', className: 'unknown' },
  } as const
  const selected = presentation[normalized]
  return <span className={`status status-${selected.className}`}>{selected.copy}</span>
}
