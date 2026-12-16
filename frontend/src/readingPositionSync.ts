import { savePosition } from './api'
import { createReadingPositionCoordinator } from './readingPositionCoordinator'

const coordinators = new Map<string, ReturnType<typeof createReadingPositionCoordinator>>()

export function readingPositionSyncFor(accountId: string) {
  let coordinator = coordinators.get(accountId)
  if (!coordinator) {
    coordinator = createReadingPositionCoordinator(savePosition)
    coordinators.set(accountId, coordinator)
  }
  return coordinator
}

export function clearReadingPositionSync(accountId: string) {
  coordinators.delete(accountId)
}
