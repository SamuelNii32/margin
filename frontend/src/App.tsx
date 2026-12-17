import { useEffect, useRef, useState } from 'react'
import { ApiError, getBook } from './api'
import { BookOverview } from './components/BookOverview'
import { Library } from './components/Library'
import { Reader } from './components/Reader'
import { VocabularyNotes } from './components/VocabularyNotes'
import { ChapterReview } from './components/ChapterReview'
import { findPositionChapter, migrateLegacyStoredProgress, readStoredProgress, resumeTarget } from './readingProgress'
import { clearReadingPositionSync } from './readingPositionSync'
import type { BookDetail } from './types'
import { authRequired, initializeAuth, migrateLegacyBookDeviceState, signOut, subscribeAuth, type AuthStatus } from './auth'
import { SignIn } from './components/SignIn'
import { routeFromLocation, routeUrl, type AppRoute } from './navigation'

interface DestinationProps {
  route: Extract<AppRoute, { name: 'reader' | 'review' }>
  navigate: (route: AppRoute, replace?: boolean) => void
}

function DestinationState({ route, message, navigate }: DestinationProps & { message: string }) {
  return <div className="reader-screen theme-warm">
    <header className="reader-header">
      <button className="back" onClick={() => navigate({ name: 'book', bookId: route.bookId })}>← <span>Back to contents</span></button>
      <div className="reader-title"><strong>Margin</strong><span>{route.name === 'review' ? 'Chapter review' : 'Reader'}</span></div>
    </header>
    <main className="reader-state"><p>{message}</p><button className="primary" onClick={() => navigate({ name: 'library' }, true)}>My books</button></main>
  </div>
}

function BookDestination({ route, navigate, accountId }: DestinationProps & { accountId: string }) {
  const [book, setBook] = useState<BookDetail>()
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true
    setBook(undefined); setError('')
    void getBook(route.bookId).then(value => {
      if (!active) return
      migrateLegacyBookDeviceState(accountId, value.id)
      migrateLegacyStoredProgress(accountId, value.id)
      setBook(value)
    }).catch(reason => {
      if (!active) return
      setError(reason instanceof ApiError && reason.status === 404
        ? 'This book or saved destination is no longer available.'
        : reason instanceof Error ? reason.message : 'This destination could not be opened.')
    })
    return () => { active = false }
  }, [accountId, route.bookId])

  if (error) return <DestinationState route={route} navigate={navigate} message={error} />
  if (!book) return <DestinationState route={route} navigate={navigate} message={route.name === 'review' ? 'Opening chapter review…' : 'Opening your reading place…'} />
  const routedChapter = book.chapters.find(item => item.id === route.chapterId)
  const resolvedResume = route.name === 'reader' && route.intent === 'continue' ? resumeTarget(book, readStoredProgress(accountId, book.id)) : undefined
  const chapter = resolvedResume?.chapter ?? routedChapter
  if (!chapter) return <DestinationState route={route} navigate={navigate} message="This chapter is no longer in the saved contents." />

  if (route.name === 'reader') {
    return <Reader accountId={accountId} book={book} chapter={chapter} intent={route.intent}
      onBack={() => navigate({ name: 'book', bookId: book.id })}
      onRequiredReview={(chapterId) => navigate({ name: 'review', bookId: book.id, chapterId })}
      onUseServerPosition={(position) => {
        const positionedChapter = findPositionChapter(book, position)
        navigate(positionedChapter
          ? { name: 'reader', bookId: book.id, chapterId: positionedChapter.id, intent: 'continue' }
          : { name: 'book', bookId: book.id })
      }}
      onReview={() => navigate({ name: 'review', bookId: book.id, chapterId: chapter.id })}
      onOpenVocabulary={() => navigate({ name: 'vocabulary', bookId: book.id, returnChapterId: chapter.id })} />
  }

  const next = book.chapters.filter(item => item.kind === 'chapter' && !item.isFrontMatter && item.order > chapter.order).sort((a, b) => a.order - b.order)[0]
  return <ChapterReview book={book} chapter={chapter} accountId={accountId}
    onBack={() => navigate({ name: 'reader', bookId: book.id, chapterId: chapter.id, intent: 'continue' })}
    onContents={() => navigate({ name: 'book', bookId: book.id })}
    onSplit={() => navigate({ name: 'book', bookId: book.id })}
    onContinue={() => next
      ? navigate({ name: 'reader', bookId: book.id, chapterId: next.id, intent: 'chapter' })
      : navigate({ name: 'book', bookId: book.id })} />
}

export function App() {
  const [route, setRoute] = useState<AppRoute>(() => routeFromLocation(window.location.pathname, window.location.search))
  const [authStatus, setAuthStatus] = useState<AuthStatus | 'loading'>(() => authRequired ? 'loading' : 'authenticated')
  const [accountId, setAccountId] = useState(() => authRequired ? '' : 'local-development')
  const [authMessage, setAuthMessage] = useState('')
  const explicitSignOut = useRef(false)

  const navigate = (next: AppRoute, replace = false) => {
    const url = routeUrl(next)
    if (replace) window.history.replaceState({}, '', url)
    else window.history.pushState({}, '', url)
    setRoute(next)
    window.scrollTo({ top: 0 })
  }

  useEffect(() => {
    if (!authRequired) return
    let active = true
    const apply = (snapshot: Awaited<ReturnType<typeof initializeAuth>>) => {
      if (!active) return
      setAuthMessage(snapshot.message ?? '')
      setAuthStatus(snapshot.status)
      setAccountId(snapshot.status === 'authenticated' ? snapshot.userId ?? '' : '')
    }
    const unsubscribe = subscribeAuth(apply)
    void initializeAuth().then(apply)
    return () => { active = false; unsubscribe() }
  }, [])

  useEffect(() => {
    const onPopState = () => setRoute(routeFromLocation(window.location.pathname, window.location.search))
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  useEffect(() => () => { if (accountId) clearReadingPositionSync(accountId) }, [accountId])

  if (authStatus === 'loading') return <main className="shell auth-shell"><section className="auth-card"><p>Restoring your private session…</p></section></main>
  if (authStatus === 'unavailable') return <main className="shell auth-shell"><section className="auth-card"><h1>Can’t verify sign-in</h1><p>{authMessage}</p><button className="primary" onClick={() => { setAuthStatus('loading'); void initializeAuth().then(snapshot => { setAuthMessage(snapshot.message ?? ''); setAuthStatus(snapshot.status) }) }}>Try again</button></section></main>
  if (authStatus === 'signedOut') return <SignIn onSignedIn={() => { explicitSignOut.current = false; setAuthStatus('authenticated') }} />

  if (route.name === 'book') {
    return <BookOverview key={accountId} accountId={accountId} bookId={route.bookId} onBack={() => navigate({ name: 'library' })} onRecover={() => navigate({ name: 'library' }, true)}
      onRead={(book, chapter, intent) => navigate({ name: 'reader', bookId: book.id, chapterId: chapter.id, intent })}
      onVocabulary={() => navigate({ name: 'vocabulary', bookId: route.bookId })} />
  }
  if (route.name === 'reader' || route.name === 'review') return <BookDestination key={accountId} route={route} navigate={navigate} accountId={accountId} />
  if (route.name === 'vocabulary') return <VocabularyNotes key={accountId} accountId={accountId} bookId={route.bookId} onBooks={() => navigate({ name: 'library' }, true)} onBack={() => navigate(route.returnChapterId
    ? { name: 'reader', bookId: route.bookId, chapterId: route.returnChapterId, intent: 'continue' }
    : { name: 'book', bookId: route.bookId })} />
  return <Library key={accountId} onOpen={(bookId) => navigate({ name: 'book', bookId })} onSignOut={authRequired ? async () => {
    explicitSignOut.current = true
    navigate({ name: 'library' }, true)
    setAuthStatus('signedOut')
    await signOut()
  } : undefined} />
}
