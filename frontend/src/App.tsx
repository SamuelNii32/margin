import { useEffect, useRef, useState } from 'react'
import { BookOverview } from './components/BookOverview'
import { Library } from './components/Library'
import { Reader } from './components/Reader'
import { VocabularyNotes } from './components/VocabularyNotes'
import { ChapterReview } from './components/ChapterReview'
import { findPositionChapter } from './readingProgress'
import type { BookDetail, Chapter, ReadingIntent, ReadingPosition } from './types'
import { authRequired, initializeAuth, signOut, subscribeAuth, type AuthStatus } from './auth'
import { SignIn } from './components/SignIn'

type ReaderScreen = { name: 'reader'; book: BookDetail; chapter: Chapter; intent: ReadingIntent; position?: ReadingPosition }
type ReviewScreen = { name: 'review'; book: BookDetail; chapter: Chapter }
type Screen = { name: 'library' } | { name: 'book'; bookId: string } | ReaderScreen | ReviewScreen | { name: 'vocabulary'; bookId: string; returnReader?: ReaderScreen }
type SafeDestination = { name: 'library' } | { name: 'book'; bookId: string } | { name: 'vocabulary'; bookId: string }

const safeDestination = (screen: Screen): SafeDestination => {
  if (screen.name === 'reader' || screen.name === 'review') return { name: 'book', bookId: screen.book.id }
  if (screen.name === 'vocabulary') return { name: 'vocabulary', bookId: screen.bookId }
  return screen
}

export function App() {
  const [screen, setScreen] = useState<Screen>({ name: 'library' })
  const [authStatus, setAuthStatus] = useState<AuthStatus | 'loading'>(() => authRequired ? 'loading' : 'authenticated')
  const [authMessage, setAuthMessage] = useState('')
  const [pendingDestination, setPendingDestination] = useState<SafeDestination>()
  const screenRef = useRef(screen)
  const explicitSignOut = useRef(false)
  screenRef.current = screen

  useEffect(() => {
    if (!authRequired) return
    let active = true
    const apply = (snapshot: Awaited<ReturnType<typeof initializeAuth>>) => {
      if (!active) return
      if (snapshot.status === 'signedOut') {
        if (!explicitSignOut.current) setPendingDestination(safeDestination(screenRef.current))
        setScreen({ name: 'library' })
      }
      setAuthMessage(snapshot.message ?? '')
      setAuthStatus(snapshot.status)
    }
    const unsubscribe = subscribeAuth(apply)
    void initializeAuth().then(apply)
    return () => { active = false; unsubscribe() }
  }, [])

  useEffect(() => {
    const onPopState = () => setScreen({ name: 'library' })
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  const navigate = (next: Screen) => {
    setScreen(next)
    window.scrollTo({ top: 0 })
  }

  if (authStatus === 'loading') return <main className="shell auth-shell"><section className="auth-card"><p>Restoring your private session…</p></section></main>
  if (authStatus === 'unavailable') return <main className="shell auth-shell"><section className="auth-card"><h1>Can’t verify sign-in</h1><p>{authMessage}</p><button className="primary" onClick={() => { setAuthStatus('loading'); void initializeAuth().then(snapshot => { setAuthMessage(snapshot.message ?? ''); setAuthStatus(snapshot.status) }) }}>Try again</button></section></main>
  if (authStatus === 'signedOut') return <SignIn onSignedIn={() => {
    explicitSignOut.current = false
    setAuthStatus('authenticated')
    if (pendingDestination) { setScreen(pendingDestination); setPendingDestination(undefined) }
  }} />

  if (screen.name === 'book') {
    return <BookOverview bookId={screen.bookId} onBack={() => navigate({ name: 'library' })} onRead={(book, chapter, intent, position) => navigate({ name: 'reader', book, chapter, intent, position })}
      onVocabulary={() => navigate({ name: 'vocabulary', bookId: screen.bookId })} />
  }
  if (screen.name === 'reader') {
    return <Reader book={screen.book} chapter={screen.chapter} intent={screen.intent} resumePosition={screen.position}
      onBack={() => navigate({ name: 'book', bookId: screen.book.id })}
      onUseServerPosition={(position) => {
        const chapter = findPositionChapter(screen.book, position)
        navigate(chapter ? { name: 'reader', book: { ...screen.book, position }, chapter, intent: 'continue', position } : { name: 'book', bookId: screen.book.id })
      }} onReview={() => navigate({ name: 'review', book: screen.book, chapter: screen.chapter })} onOpenVocabulary={(position) => navigate({ name: 'vocabulary', bookId: screen.book.id,
        returnReader: { name: 'reader', book: { ...screen.book, position: position ?? screen.book.position }, chapter: screen.chapter, intent: 'continue', position: position ?? screen.position } })} />
  }
  if (screen.name === 'review') {
    const next = screen.book.chapters.filter(item => item.kind === 'chapter' && !item.isFrontMatter && item.order > screen.chapter.order).sort((a, b) => a.order - b.order)[0]
    return <ChapterReview book={screen.book} chapter={screen.chapter} onBack={() => navigate({ name: 'reader', book: screen.book, chapter: screen.chapter, intent: 'chapter' })} onSplit={() => navigate({ name: 'book', bookId: screen.book.id })}
      onContinue={() => next ? navigate({ name: 'reader', book: screen.book, chapter: next, intent: 'chapter' }) : navigate({ name: 'book', bookId: screen.book.id })} />
  }
  if (screen.name === 'vocabulary') return <VocabularyNotes bookId={screen.bookId} onBack={() => navigate(screen.returnReader ?? { name: 'book', bookId: screen.bookId })} />
  return <Library onOpen={(bookId) => navigate({ name: 'book', bookId })} onSignOut={authRequired ? async () => {
    explicitSignOut.current = true
    setPendingDestination(undefined)
    setScreen({ name: 'library' })
    setAuthStatus('signedOut')
    await signOut()
  } : undefined} />
}
