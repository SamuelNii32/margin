import type { BookDetail, BookSummary, Chapter, ChapterCandidate, ChapterReview, ContentsOrigin, ParagraphLocation, ParagraphPage, ReaderData, ReadingPosition, ReadingSectionKind, ReadingSectionProposal, TextSelectionAnchor, VocabularyLookup, VocabularyNote, VocabularyPracticeSession } from './types'
import { normalizeBookStatus } from './bookStatus'
import { getAuthorizationHeaders, refreshSessionAfterUnauthorized } from './auth'
import { authenticatedFetch } from './authenticatedFetch'

const apiBase = (import.meta.env?.VITE_API_BASE_URL ?? '').replace(/\/+$/, '')

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await authenticatedFetch(`${apiBase}${path}`, init, {
    getAuthorizationHeaders,
    refreshAfterUnauthorized: refreshSessionAfterUnauthorized,
  })
  if (!response.ok) {
    const body = await response.json().catch(() => null) as { error?: string; code?: string; errors?: Record<string, string[]>; current?: ReadingPosition; originalSentence?: string; sourcePage?: number; requiredChapterId?: string; requiredChapterTitle?: string } | null
    const validation = body?.errors ? Object.values(body.errors).flat().join(' ') : undefined
    throw new ApiError(body?.error ?? validation ?? `Request failed (${response.status}).`, response.status, body?.current, body?.code, body?.originalSentence, body?.sourcePage, body?.requiredChapterId, body?.requiredChapterTitle)
  }
  if (response.status === 204) return undefined as T
  return response.json() as Promise<T>
}

export class ApiError extends Error {
  readonly status: number
  readonly current?: ReadingPosition
  readonly code?: string
  readonly sourceSentence?: string
  readonly sourcePage?: number
  readonly requiredChapterId?: string
  readonly requiredChapterTitle?: string
  constructor(message: string, status: number, current?: ReadingPosition, code?: string, sourceSentence?: string, sourcePage?: number, requiredChapterId?: string, requiredChapterTitle?: string) {
    super(message); this.status = status; this.current = current; this.code = code; this.sourceSentence = sourceSentence; this.sourcePage = sourcePage; this.requiredChapterId = requiredChapterId; this.requiredChapterTitle = requiredChapterTitle
  }
}

export const pdfFileUrl = (bookId: string) => `${apiBase}/api/books/${bookId}/pdf`
export const pdfFileSource = async (bookId: string) => ({ url: pdfFileUrl(bookId), httpHeaders: await getAuthorizationHeaders() })
type RawBookSummary = Omit<BookSummary, 'status'> & { status?: unknown }
type RawChapter = Omit<Chapter, 'kind' | 'hierarchyLevel'> & { kind?: unknown; hierarchyLevel?: unknown }
type RawBookDetail = Omit<BookDetail, 'status' | 'chapters' | 'hasCustomReadingMap' | 'contentsOrigin'> & { status?: unknown; hasCustomReadingMap?: unknown; contentsOrigin?: unknown; chapters: RawChapter[] }

const sectionKinds = new Set<ReadingSectionKind>(['frontMatter', 'part', 'chapter', 'backMatter'])

function normalizeChapter(chapter: RawChapter): Chapter {
  const kind = typeof chapter.kind === 'string' && sectionKinds.has(chapter.kind as ReadingSectionKind)
    ? chapter.kind as ReadingSectionKind
    : chapter.isFrontMatter ? 'frontMatter' : 'chapter'
  return { ...chapter, kind, hierarchyLevel: typeof chapter.hierarchyLevel === 'number' ? chapter.hierarchyLevel : 0 }
}

function normalizeSummary(book: RawBookSummary): BookSummary {
  return { ...book, status: normalizeBookStatus(book.status) }
}

function normalizeDetail(book: RawBookDetail): BookDetail {
  const custom = book.hasCustomReadingMap === true
  const origins = new Set<ContentsOrigin>(['unconfirmed', 'detected', 'manual', 'appCreated', 'continuous'])
  const contentsOrigin = typeof book.contentsOrigin === 'string' && origins.has(book.contentsOrigin as ContentsOrigin)
    ? book.contentsOrigin as ContentsOrigin
    : custom ? 'detected' : 'unconfirmed'
  return { ...book, status: normalizeBookStatus(book.status), hasCustomReadingMap: custom, contentsOrigin, chapters: book.chapters.map(normalizeChapter) }
}

export const listBooks = async () => (await request<RawBookSummary[]>('/api/books')).map(normalizeSummary)
export const getBook = async (bookId: string) => normalizeDetail(await request<RawBookDetail>(`/api/books/${bookId}`))
export const getParagraphs = (bookId: string, options: { query?: string; page?: number; pageSize?: number; pdfPage?: number } = {}) => {
  const parameters = new URLSearchParams()
  if (options.query) parameters.set('query', options.query)
  parameters.set('page', String(options.page ?? 1))
  parameters.set('pageSize', String(options.pageSize ?? 20))
  if (options.pdfPage) parameters.set('pdfPage', String(options.pdfPage))
  return request<ParagraphPage>(`/api/books/${bookId}/paragraphs?${parameters}`)
}
export const getParagraphLocation = (bookId: string, paragraphId: string) => request<ParagraphLocation>(`/api/books/${bookId}/paragraphs/${paragraphId}/location`)
export const getChapterCandidates = async (bookId: string) => (await request<ChapterCandidate[]>(`/api/books/${bookId}/chapter-candidates`)).map(candidate => ({
  ...candidate,
  suggestedKind: sectionKinds.has(candidate.suggestedKind) ? candidate.suggestedKind : 'chapter',
  hierarchyLevel: Number.isInteger(candidate.hierarchyLevel) ? candidate.hierarchyLevel : 0,
  confidence: candidate.confidence ?? 'low',
  reason: candidate.reason ?? 'The document provides limited structural evidence; verify this suggestion.',
  recommended: candidate.recommended === true,
}))
export const getReadingSectionProposal = (bookId: string) => request<ReadingSectionProposal[]>(`/api/books/${bookId}/reading-section-proposal`)
export const getReader = (bookId: string, chapterId: string) => request<ReaderData>(`/api/books/${bookId}/chapters/${chapterId}/reader`)
export const startChapterReview = (bookId: string, chapterId: string, requestId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/start`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId }) })
export const saveReviewQuestionDraft = (bookId: string, chapterId: string, reviewId: string, questionId: string, text: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/questions/${questionId}/draft`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) })
export const submitReviewQuestion = (bookId: string, chapterId: string, reviewId: string, questionId: string, text: string, submissionId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/questions/${questionId}/submit`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text, submissionId }) })
export const saveReviewSummaryDraft = (bookId: string, chapterId: string, reviewId: string, text: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/summary/draft`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) })
export const submitReviewSummary = (bookId: string, chapterId: string, reviewId: string, text: string, submissionId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/summary/submit`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text, submissionId }) })
export const submitChapterReviewBatch = (bookId: string, chapterId: string, reviewId: string, requestId: string, responses: { kind: 'question' | 'summary'; questionId: string | null; text: string; submissionId: string; baseRevision?: number | null }[]) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/submit`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId, responses }) })
export const retryChapterReviewBatchSave = (bookId: string, chapterId: string, reviewId: string, recoveryToken: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/retry-batch-save`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }) })
export const explainReviewQuestionFeedback = (bookId: string, chapterId: string, reviewId: string, questionId: string, requestId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/questions/${questionId}/explain-feedback`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId }) })
export const explainReviewSummaryFeedback = (bookId: string, chapterId: string, reviewId: string, requestId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/summary/explain-feedback`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId }) })
export const continueChapterReview = (bookId: string, chapterId: string, reviewId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/continue-anyway`, { method: 'POST' })
export const retryChapterReview = (bookId: string, chapterId: string, reviewId: string, requestId: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/retry`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId }) })
export const retryChapterReviewSave = (bookId: string, chapterId: string, reviewId: string, recoveryToken: string) => request<ChapterReview>(`/api/books/${bookId}/chapters/${chapterId}/review/${reviewId}/retry-save`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }) })

export async function uploadBook(file: File, title: string): Promise<BookDetail> {
  const data = new FormData()
  data.append('file', file)
  const query = title.trim() ? `?title=${encodeURIComponent(title.trim())}` : ''
  return normalizeDetail(await request<RawBookDetail>(`/api/books${query}`, { method: 'POST', body: data }))
}

export const retryBook = async (bookId: string) => normalizeDetail(await request<RawBookDetail>(`/api/books/${bookId}/retry`, { method: 'POST' }))

export const replaceChapters = async (bookId: string, boundaries: { title: string; startParagraphId: string; kind: string; hierarchyLevel: number }[], origin: ContentsOrigin = 'manual') =>
  normalizeDetail(await request<RawBookDetail>(`/api/books/${bookId}/chapters`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ boundaries, origin }),
  }))

export const useContinuousReading = async (bookId: string) =>
  normalizeDetail(await request<RawBookDetail>(`/api/books/${bookId}/continuous-reading`, { method: 'PUT' }))

export const savePosition = (bookId: string, paragraphId: string, textOffset: number, expectedUpdatedAt?: string) =>
  request<ReadingPosition>(`/api/books/${bookId}/position`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ paragraphId, textOffset, expectedUpdatedAt }),
  })

export const explainVocabulary = (bookId: string, selection: Pick<TextSelectionAnchor, 'paragraphId' | 'startOffset' | 'endOffset' | 'selectedText'>) =>
  request<VocabularyLookup>(`/api/books/${bookId}/vocabulary-explanations`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(selection),
  })

export const getVocabularyLookup = (bookId: string, lookupId: string) =>
  request<VocabularyLookup>(`/api/books/${bookId}/vocabulary-explanations/${lookupId}`)

export const retryVocabularyGeneration = (bookId: string, lookupId: string) =>
  request<VocabularyLookup>(`/api/books/${bookId}/vocabulary-explanations/${lookupId}/retry`, { method: 'POST' })

export const retryVocabularySave = (bookId: string, recoveryToken: string) =>
  request<VocabularyLookup>(`/api/books/${bookId}/vocabulary-explanations/retry-save`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }),
  })

export const getVocabularyNotes = (bookId: string) => request<VocabularyNote[]>(`/api/books/${bookId}/vocabulary-notes`)
export const deleteVocabularyNote = (bookId: string, noteId: string) =>
  request<void>(`/api/books/${bookId}/vocabulary-notes/${noteId}`, { method: 'DELETE' })

export interface VocabularyPracticeScopeRequest { sectionId?: string; startSectionId?: string; endSectionId?: string }
export const getVocabularyPracticeEligibility = (bookId: string, scope: VocabularyPracticeScopeRequest) =>
  request<{ eligibleCount: number; scopeTitle: string }>(`/api/books/${bookId}/vocabulary-practice/eligibility`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(scope),
  })
export const startVocabularyPractice = (bookId: string, scope: VocabularyPracticeScopeRequest, count: 3 | 5 | 10 | 15, requestId: string, mode: 'written' | 'quickQuiz') =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...scope, count, requestId, mode }),
  })
export const replaceVocabularyPractice = (bookId: string, previousSessionId: string, scope: VocabularyPracticeScopeRequest,
  count: 3 | 5 | 10 | 15, requestId: string, mode: 'written' | 'quickQuiz') =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/replace`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ previousSessionId, ...scope, count, requestId, mode }),
  })
export const getVocabularyPractice = (bookId: string, sessionId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}`)
export const retryVocabularyQuiz = (bookId: string, sessionId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/quiz/retry`, { method: 'POST' })
export const retryVocabularyQuizSave = (bookId: string, recoveryToken: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/quiz/retry-save`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }),
  })
export const submitVocabularyRecognition = (bookId: string, sessionId: string, itemId: string, answer: string | undefined, notSure: boolean, submissionId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/items/${itemId}/recognition`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ answer, notSure, submissionId }),
  })
export const startVocabularyWritten = (bookId: string, sessionId: string, requestId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/written`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId }),
  })
export const submitVocabularyWritten = (bookId: string, sessionId: string, itemId: string, meaning: string, sentence: string, submissionId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/items/${itemId}/written`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ meaning, sentence, submissionId }),
  })
export const submitVocabularyWrittenBatch = (bookId: string, sessionId: string, batchId: string,
  responses: Array<{ itemId: string; submissionId: string; meaning: string; sentence: string }>) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/written/batch`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ batchId, responses }),
  })
export const skipVocabularyWritten = (bookId: string, sessionId: string, itemId: string, submissionId: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/sessions/${sessionId}/items/${itemId}/written/skip`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ submissionId }),
  })
export const retryVocabularyWrittenSave = (bookId: string, recoveryToken: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/written/retry-save`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }),
  })
export const retryVocabularyWrittenBatchSave = (bookId: string, recoveryToken: string) =>
  request<VocabularyPracticeSession>(`/api/books/${bookId}/vocabulary-practice/written/batch/retry-save`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ recoveryToken }),
  })
