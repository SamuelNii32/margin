export function normalizePdfPage(requestedPage: number, pageCount?: number): number {
  const finitePage = Number.isFinite(requestedPage) ? Math.round(requestedPage) : 1
  return Math.max(1, Math.min(pageCount && pageCount > 0 ? pageCount : Number.MAX_SAFE_INTEGER, finitePage))
}
