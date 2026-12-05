import type { ChapterReview } from './types'

export type ChapterReviewInteraction =
  | { mode: 'results'; draftIndex: 0 }
  | { mode: 'drafting'; draftIndex: number }

export function resolveChapterReviewInteraction(review: ChapterReview, storedIndex?: number): ChapterReviewInteraction {
  const allFeedback = review.questions.every(question => question.feedback !== null) && review.summary.feedback !== null
  if (allFeedback && (review.status === 'completed' || review.status === 'needsrevisit'))
    return { mode: 'results', draftIndex: 0 }

  const firstUnassessed = review.questions.findIndex(question => question.feedback === null)
  const fallback = firstUnassessed >= 0 ? firstUnassessed : review.questions.length
  if (!Number.isInteger(storedIndex)) return { mode: 'drafting', draftIndex: fallback }

  const candidate = storedIndex!
  const overviewIndex = review.questions.length + 1
  if (candidate < 0 || candidate > overviewIndex) return { mode: 'drafting', draftIndex: fallback }
  if (candidate < review.questions.length && review.questions[candidate].feedback !== null)
    return { mode: 'drafting', draftIndex: fallback }
  if (candidate === review.questions.length && review.summary.feedback !== null)
    return { mode: 'drafting', draftIndex: fallback }
  return { mode: 'drafting', draftIndex: candidate }
}
