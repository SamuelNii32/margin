export type AppRoute =
  | { name: 'library' }
  | { name: 'book'; bookId: string }
  | { name: 'reader'; bookId: string; chapterId: string; intent: 'start' | 'continue' | 'chapter' }
  | { name: 'review'; bookId: string; chapterId: string }
  | { name: 'vocabulary'; bookId: string; returnChapterId?: string }

const id = '[0-9a-fA-F-]+'

export function routeFromLocation(pathname: string, search = ''): AppRoute {
  const path = pathname.replace(/\/+$/, '') || '/'
  let match = path.match(new RegExp(`^/books/(${id})/chapters/(${id})/review$`))
  if (match) return { name: 'review', bookId: match[1], chapterId: match[2] }
  match = path.match(new RegExp(`^/books/(${id})/chapters/(${id})/read$`))
  if (match) {
    const requested = new URLSearchParams(search).get('intent')
    const intent = requested === 'start' || requested === 'chapter' ? requested : 'continue'
    return { name: 'reader', bookId: match[1], chapterId: match[2], intent }
  }
  match = path.match(new RegExp(`^/books/(${id})/vocabulary$`))
  if (match) {
    const returnChapterId = new URLSearchParams(search).get('returnChapter') ?? undefined
    return returnChapterId && new RegExp(`^${id}$`).test(returnChapterId)
      ? { name: 'vocabulary', bookId: match[1], returnChapterId }
      : { name: 'vocabulary', bookId: match[1] }
  }
  match = path.match(new RegExp(`^/books/(${id})$`))
  if (match) return { name: 'book', bookId: match[1] }
  return { name: 'library' }
}

export function routeUrl(route: AppRoute) {
  if (route.name === 'library') return '/'
  if (route.name === 'book') return `/books/${route.bookId}`
  if (route.name === 'vocabulary') {
    const query = route.returnChapterId ? `?returnChapter=${encodeURIComponent(route.returnChapterId)}` : ''
    return `/books/${route.bookId}/vocabulary${query}`
  }
  if (route.name === 'review') return `/books/${route.bookId}/chapters/${route.chapterId}/review`
  return `/books/${route.bookId}/chapters/${route.chapterId}/read?intent=${route.intent}`
}
