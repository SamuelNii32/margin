export type ProcessingStatus = 'pending' | 'processing' | 'ready' | 'failed'
export type BookStatus = ProcessingStatus | 'unknown'
export type ReadingSectionKind = 'frontMatter' | 'part' | 'chapter' | 'backMatter'
export type CandidateConfidence = 'high' | 'medium' | 'low'
export type ContentsOrigin = 'unconfirmed' | 'detected' | 'manual' | 'appCreated' | 'continuous'

export interface BookSummary {
  id: string
  title: string
  originalFileName: string
  pageCount: number
  status: BookStatus
  error?: string
  createdAt: string
}

export interface Paragraph {
  id: string
  readingOrder: number
  pageNumber: number
  pageParagraphIndex: number
  text: string
}
export interface ParagraphLocation { id: string; readingOrder: number; textLength: number }

export interface Chapter {
  id: string
  order: number
  title: string
  isFrontMatter: boolean
  kind: ReadingSectionKind
  hierarchyLevel: number
  parentSectionTitle?: string
  startParagraphId: string
  startReadingOrder: number
  endReadingOrder: number
  startPage: number
  endPage: number
  openingPreview: string
  endingPreview: string
}

export interface ChapterCandidate {
  title: string
  startParagraphId: string
  startReadingOrder: number
  startPage: number
  endPage: number
  source: string
  suggestedKind: ReadingSectionKind
  hierarchyLevel: number
  parentTitle?: string
  confidence: CandidateConfidence
  reason: string
  recommended: boolean
  openingPreview: string
  endingPreview: string
}

export interface ParagraphPage {
  items: Paragraph[]
  total: number
  page: number
  pageSize: number
  firstPdfPage: number
  lastPdfPage: number
}

export interface BookDetail extends Omit<BookSummary, 'createdAt'> { hasCustomReadingMap: boolean; contentsOrigin: ContentsOrigin; chapters: Chapter[]; position?: ReadingPosition }
export interface ReadingSectionProposal { title: string; startParagraphId: string; startReadingOrder: number; endReadingOrder: number; approximateWordCount: number; startPage: number; endPage: number }
export interface ReadingPosition { paragraphId: string; readingOrder: number; textOffset: number; updatedAt: string }
export type ReadingIntent = 'start' | 'continue' | 'chapter'
export interface ReaderData {
  bookId: string
  bookTitle: string
  chapter: Chapter
  paragraphs: Paragraph[]
  position?: ReadingPosition
}
export interface ChapterReviewFeedback {
  status: 'understood' | 'partially_understood' | 'needs_revision'
  understandingFeedback: string
  writing: {
    spelling: ChapterReviewWritingCorrection[]
    grammarCorrections?: ChapterReviewWritingCorrection[]
    grammar: string | null
    unclearWording: { original: string; suggestion: string }[]
    isStructured: boolean
    availability: 'available' | 'partial' | 'unavailable'
    grammarFeedbackAvailable: boolean
  }
  sourcePages: number[]
  explanation: string | null
}
export interface ChapterReviewWritingCorrection {
  original: string
  correction: string
  explanation: string | null
  startOffset: number | null
  endOffset: number | null
}
export interface ChapterReviewQuestion { id: string; order: number; prompt: string; draft: string | null; submittedText: string | null; revision: number | null; feedback: ChapterReviewFeedback | null }
export interface ChapterReview { id: string; bookId: string; chapterId: string; sectionTitle: string; status: 'inprogress' | 'completed' | 'needsrevisit' | 'failed'; generationStatus: 'pending' | 'ready' | 'failed'; generationFailureCode: string | null; generationFailure: string | null; generationRecoveryToken: string | null; batchFailureCode: string | null; batchFailure: string | null; batchRecoveryToken: string | null; questions: ChapterReviewQuestion[]; summary: { prompt: string; draft: string | null; submittedText: string | null; revision: number | null; feedback: ChapterReviewFeedback | null }; canContinueAnyway: boolean; updatedAt: string }

export interface VocabularyExplanation {
  contextualMeaning: string
  plainEnglishExplanation: string
  examples: string[]
  sourcePage: number
}

export interface VocabularyNote extends VocabularyExplanation {
  id: string
  bookId: string
  paragraphId: string
  startOffset: number
  endOffset: number
  selectedText: string
  originalSentence: string
  sectionId?: string
  sectionTitle: string
  sectionKind: ReadingSectionKind
  contentsOrigin: ContentsOrigin
  sectionOrder: number
  readingOrder: number
  createdAt: string
}

export type VocabularyLookupState = 'pending' | 'saved' | 'failed' | 'couldntSave'
export interface VocabularyLookup {
  state: VocabularyLookupState
  lookupId: string
  attemptId: string
  originalSentence: string
  note?: VocabularyNote
  explanation?: VocabularyExplanation
  errorCode?: string
  error?: string
  recoveryToken?: string
  retryAfter?: string
  cacheHit: boolean
}

export interface TextSelectionAnchor {
  paragraphId: string
  startOffset: number
  endOffset: number
  selectedText: string
  pageNumber: number
  rect: { left: number; right: number; top: number; bottom: number; width: number; height: number }
  expandedFrom?: string
}

export interface VocabularyPracticeItem {
  id: string
  order: number
  selectedText: string | null
  questionSentence: string
  mode: 'choice' | 'typed'
  choices: string[]
  submittedAnswer: string | null
  answered: boolean
  correct: boolean | null
  skipped: boolean
  answerExplanation: string | null
  contextualMeaning: string | null
  sourcePage: number
  sourceSentence: string | null
  writtenOrder: number | null
  writtenSkipped: boolean
  writtenAttempts: VocabularyWrittenAttempt[]
}
export interface VocabularyWrittenAttempt {
  id: string
  revision: number
  status: 'pending' | 'ready' | 'failed' | 'couldntSave'
  meaningAnswer: string
  sentenceAnswer: string
  meaningUnderstood: boolean | null
  meaningFeedback: string | null
  usageCorrect: boolean | null
  usageFeedback: string | null
  grammarCorrect: boolean | null
  grammarFeedback: string | null
  suggestedCorrection: string | null
  errorCode: string | null
  errorMessage: string | null
  recoveryToken: string | null
  updatedAt: string
}
export interface VocabularyPracticeSession {
  id: string
  bookId: string
  scopeTitle: string
  status: 'recognition' | 'written' | 'completed' | 'abandoned'
  mode: 'legacy' | 'written' | 'quickQuiz'
  requestedCount: number
  eligibleCount: number
  writtenStartedAt: string | null
  writtenBatchStatus: 'notstarted' | 'pending' | 'ready' | 'failed' | 'couldntSave'
  writtenBatchErrorCode: string | null
  writtenBatchError: string | null
  writtenBatchRecoveryToken: string | null
  quizGenerationStatus: 'notrequired' | 'pending' | 'ready' | 'failed' | 'couldntSave'
  quizGenerationErrorCode: string | null
  quizGenerationError: string | null
  quizRecoveryToken: string | null
  items: VocabularyPracticeItem[]
  updatedAt: string
}
