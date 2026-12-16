import type { BookDetail, Chapter, ReadingPosition } from './types'

export interface StoredReadingProgress {
  position: ReadingPosition
  serverUpdatedAt?: string
  conflict?: ReadingPosition
}
export interface LegacyStoredReadingProgress {
  position: Omit<ReadingPosition, 'readingOrder'>
  serverUpdatedAt?: string
  conflict?: ReadingPosition
}

export interface ResumeTarget { chapter: Chapter; position: ReadingPosition; source: 'local' | 'server'; conflicted: boolean }
export interface ResumePosition { position: ReadingPosition; source: 'local' | 'server'; conflicted: boolean }

const introductionTitle = /^(introduction|introductory note|preface|foreword|prologue)\b/i

export function requiresChapterReview(chapter: Chapter) {
  return chapter.kind === 'chapter' && !chapter.isFrontMatter && !introductionTitle.test(chapter.title.trim())
}

export function progressKey(accountId: string, bookId: string) { return `margin:position:${accountId}:${bookId}` }

export function migrateLegacyStoredProgress(accountId: string, bookId: string) {
  const legacyKey = `margin:position:${bookId}`
  const nextKey = progressKey(accountId, bookId)
  const legacy = localStorage.getItem(legacyKey)
  if (legacy !== null && localStorage.getItem(nextKey) === null) localStorage.setItem(nextKey, legacy)
  if (legacy !== null) localStorage.removeItem(legacyKey)
}

export function readStoredProgress(accountId: string, bookId: string): StoredReadingProgress | undefined {
  try {
    const raw = JSON.parse(localStorage.getItem(progressKey(accountId, bookId)) ?? '') as StoredReadingProgress | ReadingPosition
    const progress = 'position' in raw ? raw : { position: raw }
    return validPosition(progress.position) ? progress : undefined
  } catch { return undefined }
}

export function readLegacyStoredProgress(accountId: string, bookId: string): LegacyStoredReadingProgress | undefined {
  try {
    const raw = JSON.parse(localStorage.getItem(progressKey(accountId, bookId)) ?? '') as Record<string, unknown>
    const wrapped = raw && typeof raw === 'object' && 'position' in raw
    const candidate = (wrapped ? raw.position : raw) as Record<string, unknown>
    if (!candidate || Number.isInteger(candidate.readingOrder)) return undefined
    if (typeof candidate.paragraphId !== 'string' || !Number.isInteger(candidate.textOffset) || Number(candidate.textOffset) < 0 || typeof candidate.updatedAt !== 'string' || Number.isNaN(Date.parse(candidate.updatedAt))) return undefined
    return {
      position: { paragraphId: candidate.paragraphId, textOffset: Number(candidate.textOffset), updatedAt: candidate.updatedAt },
      serverUpdatedAt: typeof raw.serverUpdatedAt === 'string' ? raw.serverUpdatedAt : undefined,
      conflict: raw.conflict as ReadingPosition | undefined,
    }
  } catch { return undefined }
}

export function writeStoredProgress(accountId: string, bookId: string, progress: StoredReadingProgress) {
  localStorage.setItem(progressKey(accountId, bookId), JSON.stringify(progress))
}

export function findPositionChapter(book: BookDetail, position?: ReadingPosition) {
  if (!position || !validPosition(position)) return undefined
  return book.chapters.find(chapter => position.readingOrder >= chapter.startReadingOrder && position.readingOrder <= chapter.endReadingOrder)
}

export function startChapter(book: BookDetail) {
  if (!book.hasCustomReadingMap) return book.chapters[0]
  return book.chapters.find(chapter => introductionTitle.test(chapter.title.trim()) && !requiresChapterReview(chapter))
    ?? book.chapters.find(requiresChapterReview)
    ?? book.chapters[0]
}

export function resumeTarget(book: BookDetail, stored?: StoredReadingProgress): ResumeTarget | undefined {
  const resolved = resolveResumePosition(book.position, stored)
  const chapter = findPositionChapter(book, resolved?.position)
  return resolved && chapter ? { chapter, ...resolved } : undefined
}

export function resolveResumePosition(server?: ReadingPosition, stored?: StoredReadingProgress): ResumePosition | undefined {
  const pendingLocal = hasUnsyncedChanges(stored)
  const diverged = Boolean(pendingLocal && server && stored?.serverUpdatedAt !== server.updatedAt)
  if (stored && (!server || stored.conflict || pendingLocal || newer(stored.position, server))) {
    return { position: stored.position, source: 'local', conflicted: Boolean(stored.conflict || diverged) }
  }
  if (server) return { position: server, source: 'server', conflicted: false }
  return undefined
}

export function hasUnsyncedChanges(stored?: StoredReadingProgress) {
  return Boolean(stored && stored.position.updatedAt !== stored.serverUpdatedAt)
}

function validPosition(value: ReadingPosition | undefined): value is ReadingPosition {
  return Boolean(value && typeof value.paragraphId === 'string' && Number.isInteger(value.readingOrder)
    && Number.isInteger(value.textOffset) && value.textOffset >= 0 && !Number.isNaN(Date.parse(value.updatedAt)))
}

function newer(local: ReadingPosition, server: ReadingPosition) {
  return Date.parse(local.updatedAt) > Date.parse(server.updatedAt)
}
