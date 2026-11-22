export class ChapterReviewSubmissionIds {
  private readonly values = new Map<string, { text: string; id: string }>()

  get(target: string, text: string, createId: () => string = () => crypto.randomUUID()) {
    const current = this.values.get(target)
    if (current?.text === text) return current.id
    const id = createId()
    this.values.set(target, { text, id })
    return id
  }
}
