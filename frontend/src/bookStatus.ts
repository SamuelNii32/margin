import type { BookStatus, ProcessingStatus } from './types'

const knownStatuses = new Set<ProcessingStatus>(['pending', 'processing', 'ready', 'failed'])

export function normalizeBookStatus(value: unknown): BookStatus {
  return typeof value === 'string' && knownStatuses.has(value as ProcessingStatus)
    ? value as ProcessingStatus
    : 'unknown'
}
