export interface ChapterReviewRevisionDraft {
  text: string
  baseRevision: number
}

type DraftStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>

export const chapterReviewDraftKey = (accountId: string, bookId: string, reviewId: string) =>
  `margin:chapter-review-drafts:${accountId}:${bookId}:${reviewId}`

export function loadChapterReviewDrafts(storage: DraftStorage, accountId: string, bookId: string, reviewId: string): Record<string, ChapterReviewRevisionDraft> {
  try {
    const parsed = JSON.parse(storage.getItem(chapterReviewDraftKey(accountId, bookId, reviewId)) ?? '{}') as Record<string, ChapterReviewRevisionDraft>
    return Object.fromEntries(Object.entries(parsed).filter(([, value]) => value && typeof value.text === 'string' && Number.isInteger(value.baseRevision) && value.baseRevision >= 0))
  } catch {
    storage.removeItem(chapterReviewDraftKey(accountId, bookId, reviewId))
    return {}
  }
}

export function saveChapterReviewDrafts(storage: DraftStorage, accountId: string, bookId: string, reviewId: string, drafts: Record<string, ChapterReviewRevisionDraft>) {
  const key = chapterReviewDraftKey(accountId, bookId, reviewId)
  if (Object.keys(drafts).length === 0) storage.removeItem(key)
  else storage.setItem(key, JSON.stringify(drafts))
}
