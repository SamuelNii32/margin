import type { ReadingPosition } from './types'

type Save = (bookId: string, paragraphId: string, textOffset: number, expectedUpdatedAt?: string) => Promise<ReadingPosition>
type ConflictError = Error & { status?: number; current?: ReadingPosition }
interface BookQueue { tail: Promise<void>; latest?: ReadingPosition; conflict?: ReadingPosition; conflictFailure?: unknown }

export function createReadingPositionCoordinator(save: Save) {
  const queues = new Map<string, BookQueue>()
  const queueFor = (bookId: string) => {
    let queue = queues.get(bookId)
    if (!queue) { queue = { tail: Promise.resolve() }; queues.set(bookId, queue) }
    return queue
  }
  const enqueue = (bookId: string, paragraphId: string, textOffset: number, expectedUpdatedAt?: string, resolving = false) => {
    const queue = queueFor(bookId)
    const operation = queue.tail.then(async () => {
      if (queue.conflict && !resolving) throw queue.conflictFailure ?? Object.assign(new Error('The reading position has changed.'), { status: 409, current: queue.conflict })
      const expected = resolving ? expectedUpdatedAt : queue.latest?.updatedAt ?? expectedUpdatedAt
      try {
        const saved = await save(bookId, paragraphId, textOffset, expected)
        queue.latest = saved; queue.conflict = undefined; queue.conflictFailure = undefined
        return saved
      } catch (reason) {
        const failure = reason as ConflictError
        if (failure?.status === 409 && failure.current) { queue.conflict = failure.current; queue.conflictFailure = reason }
        throw reason
      }
    })
    queue.tail = operation.then(() => undefined, () => undefined)
    return operation
  }

  return {
    save: (bookId: string, paragraphId: string, textOffset: number, expectedUpdatedAt?: string) => enqueue(bookId, paragraphId, textOffset, expectedUpdatedAt),
    resolve: (bookId: string, paragraphId: string, textOffset: number, remoteUpdatedAt: string) => enqueue(bookId, paragraphId, textOffset, remoteUpdatedAt, true),
    wait: (bookId: string) => queueFor(bookId).tail,
    recognizes: (bookId: string, position?: ReadingPosition) => Boolean(position && queueFor(bookId).latest?.updatedAt === position.updatedAt),
    observe: (bookId: string, position?: ReadingPosition) => { if (position) queueFor(bookId).latest = position },
    adopt: (bookId: string, position: ReadingPosition) => { const queue = queueFor(bookId); queue.latest = position; queue.conflict = undefined; queue.conflictFailure = undefined },
  }
}
