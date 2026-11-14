export type WrittenDraft = { meaning: string; sentence: string; updatedAt?: string }

type DraftStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>

export const writtenDraftStorageKey = (accountId: string, bookId: string, sessionId: string, itemId: string) =>
  `margin:vocabulary-writing:${accountId}:${bookId}:${sessionId}:${itemId}`

export const readWrittenDraft = (storage: DraftStorage, accountId: string, bookId: string, sessionId: string, itemId: string): WrittenDraft | undefined => {
  const key = writtenDraftStorageKey(accountId, bookId, sessionId, itemId)
  const stored = storage.getItem(key)
  if (!stored) return undefined
  try { return JSON.parse(stored) as WrittenDraft }
  catch { storage.removeItem(key); return undefined }
}

export const saveWrittenDraft = (storage: DraftStorage, accountId: string, bookId: string, sessionId: string, itemId: string, draft: WrittenDraft) =>
  storage.setItem(writtenDraftStorageKey(accountId, bookId, sessionId, itemId), JSON.stringify(draft))

export const completeWrittenDraft = (draft?: WrittenDraft) => Boolean(draft?.meaning.trim() && draft?.sentence.trim())
