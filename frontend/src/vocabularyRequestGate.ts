export function createVocabularyRequestGate() {
  let current = 0
  return {
    begin() { current += 1; return current },
    invalidate() { current += 1 },
    isCurrent(requestId: number) { return requestId === current },
  }
}
