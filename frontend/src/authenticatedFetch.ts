export type AuthTransport = {
  getAuthorizationHeaders: () => Promise<Record<string, string>>
  refreshAfterUnauthorized: () => Promise<{ status: 'refreshed'; accessToken: string } | { status: 'signedOut' | 'unavailable' }>
}

export const createSingleFlight = <T>(operation: () => Promise<T>) => {
  let inFlight: Promise<T> | undefined
  return () => {
    inFlight ??= operation().finally(() => { inFlight = undefined })
    return inFlight
  }
}

export const isTemporaryAuthError = (error: unknown) => {
  if (!error || typeof error !== 'object') return false
  const candidate = error as { name?: string; status?: number; message?: string }
  return candidate.name === 'AuthRetryableFetchError'
    || candidate.status === 0
    || (typeof candidate.status === 'number' && candidate.status >= 500)
    || /fetch|network|offline|timeout|timed out|connection/i.test(candidate.message ?? '')
}

const withHeaders = (init: RequestInit | undefined, authorization: Record<string, string>) => {
  const headers = new Headers(init?.headers)
  for (const [name, value] of Object.entries(authorization)) headers.set(name, value)
  return { ...init, headers }
}

export async function authenticatedFetch(input: RequestInfo | URL, init: RequestInit | undefined, auth: AuthTransport, fetcher: typeof fetch = fetch) {
  const first = await fetcher(input, withHeaders(init, await auth.getAuthorizationHeaders()))
  if (first.status !== 401) return first

  const refresh = await auth.refreshAfterUnauthorized()
  if (refresh.status === 'unavailable') throw new Error('Margin could not refresh sign-in because the network is unavailable. Your work is still on this device; try again when connected.')
  if (refresh.status !== 'refreshed') return first

  // Reuse the exact body and idempotency fields. There is no recursive retry and no new request ID.
  return fetcher(input, withHeaders(init, { Authorization: `Bearer ${refresh.accessToken}` }))
}
