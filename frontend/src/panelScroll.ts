interface CardWheelInput {
  deltaY: number
  scrollTop: number
  scrollHeight: number
  clientHeight: number
  targetInsideBody: boolean
}

export interface CardWheelDecision {
  consume: boolean
  preventDefault: boolean
  nextScrollTop?: number
}

export function cardWheelDecision(input: CardWheelInput): CardWheelDecision {
  if (input.deltaY === 0) return { consume: false, preventDefault: false }

  const maximum = Math.max(0, input.scrollHeight - input.clientHeight)
  const current = Math.min(maximum, Math.max(0, input.scrollTop))
  const next = Math.min(maximum, Math.max(0, current + input.deltaY))

  if (!input.targetInsideBody) {
    return { consume: true, preventDefault: true, nextScrollTop: next }
  }

  const canScroll = input.deltaY < 0 ? current > 0 : current < maximum
  return { consume: true, preventDefault: !canScroll }
}
