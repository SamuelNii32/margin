import { savePosition } from './api'
import { createReadingPositionCoordinator } from './readingPositionCoordinator'
export const readingPositionSync = createReadingPositionCoordinator(savePosition)
