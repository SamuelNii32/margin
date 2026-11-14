import type { VocabularyPracticeItem } from './types'

export interface PracticeCounts { correct: number; incorrect: number; skipped: number; unassessed: number }

export function nextUnanswered(items: VocabularyPracticeItem[]) {
  return items.find(item => !item.answered)
}

export function practiceCounts(items: VocabularyPracticeItem[]): PracticeCounts {
  return items.reduce<PracticeCounts>((counts, item) => {
    if (!item.answered) counts.unassessed++
    else if (item.skipped) counts.skipped++
    else if (item.correct === true) counts.correct++
    else counts.incorrect++
    return counts
  }, { correct: 0, incorrect: 0, skipped: 0, unassessed: 0 })
}
