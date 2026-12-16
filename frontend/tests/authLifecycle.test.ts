import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { authenticatedFetch, createSingleFlight, isTemporaryAuthError, type AuthTransport } from '../src/authenticatedFetch.ts'

const authSource = readFileSync(new URL('../src/auth.ts', import.meta.url), 'utf8')
const appSource = readFileSync(new URL('../src/App.tsx', import.meta.url), 'utf8')

test('Supabase owns persisted restore, foreground auto-refresh, auth events, and local sign-out', () => {
  assert.match(authSource, /createClient[\s\S]*persistSession:\s*true[\s\S]*autoRefreshToken:\s*true/)
  assert.match(authSource, /client\.auth\.getSession\(\)/)
  assert.match(authSource, /client\.auth\.onAuthStateChange/)
  assert.match(authSource, /client\.auth\.signOut\(\{ scope: 'local' \}\)/)
  assert.doesNotMatch(authSource, /auth\/v1\/token\?grant_type=refresh_token/)
})

test('a valid request uses the current token without refreshing', async () => {
  let refreshes = 0
  const auth: AuthTransport = {
    getAuthorizationHeaders: async () => ({ Authorization: 'Bearer current' }),
    refreshAfterUnauthorized: async () => { refreshes += 1; return { status: 'refreshed', accessToken: 'new' } },
  }
  const response = await authenticatedFetch('/api/books', undefined, auth, async (_input, init) => {
    assert.equal(new Headers(init?.headers).get('Authorization'), 'Bearer current')
    return new Response('{}', { status: 200 })
  })
  assert.equal(response.status, 200)
  assert.equal(refreshes, 0)
})

test('an expired token refreshes once and replays the exact mutation idempotency payload', async () => {
  const body = JSON.stringify({ text: 'private answer', submissionId: 'stable-submission-id' })
  let calls = 0
  let refreshes = 0
  const auth: AuthTransport = {
    getAuthorizationHeaders: async () => ({ Authorization: 'Bearer expired' }),
    refreshAfterUnauthorized: async () => { refreshes += 1; return { status: 'refreshed', accessToken: 'fresh' } },
  }
  const response = await authenticatedFetch('/api/review/submit', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body }, auth, async (_input, init) => {
    calls += 1
    assert.equal(init?.body, body)
    assert.equal(JSON.parse(String(init?.body)).submissionId, 'stable-submission-id')
    return new Response('{}', { status: calls === 1 ? 401 : 200 })
  })
  assert.equal(response.status, 200)
  assert.equal(calls, 2)
  assert.equal(refreshes, 1)
})

test('concurrent expired requests share one refresh operation', async () => {
  let refreshes = 0
  let release!: () => void
  const gate = new Promise<void>(resolve => { release = resolve })
  const refresh = createSingleFlight(async () => {
    refreshes += 1
    await gate
    return { status: 'refreshed' as const, accessToken: 'fresh' }
  })
  const auth: AuthTransport = { getAuthorizationHeaders: async () => ({ Authorization: 'Bearer expired' }), refreshAfterUnauthorized: refresh }
  const fetcher = async (_input: RequestInfo | URL, init?: RequestInit) => new Response('{}', {
    status: new Headers(init?.headers).get('Authorization') === 'Bearer fresh' ? 200 : 401,
  })
  const first = authenticatedFetch('/api/books', undefined, auth, fetcher)
  const second = authenticatedFetch('/api/notes', undefined, auth, fetcher)
  await Promise.resolve(); await Promise.resolve()
  release()
  assert.deepEqual((await Promise.all([first, second])).map(result => result.status), [200, 200])
  assert.equal(refreshes, 1)
})

test('invalid refresh signs out without replay, while temporary failure preserves the session', async () => {
  for (const status of ['signedOut', 'unavailable'] as const) {
    let calls = 0
    const auth: AuthTransport = {
      getAuthorizationHeaders: async () => ({ Authorization: 'Bearer expired' }),
      refreshAfterUnauthorized: async () => ({ status }),
    }
    const run = authenticatedFetch('/api/books', undefined, auth, async () => { calls += 1; return new Response('{}', { status: 401 }) })
    if (status === 'unavailable') await assert.rejects(run, /network is unavailable/)
    else assert.equal((await run).status, 401)
    assert.equal(calls, 1)
  }
  assert.equal(isTemporaryAuthError({ name: 'AuthRetryableFetchError', message: 'fetch failed' }), true)
  assert.equal(isTemporaryAuthError({ status: 400, message: 'Invalid Refresh Token' }), false)
})

test('403 is access denied and a repeated 401 cannot create a refresh loop', async () => {
  let refreshes = 0
  const auth: AuthTransport = {
    getAuthorizationHeaders: async () => ({ Authorization: 'Bearer token' }),
    refreshAfterUnauthorized: async () => { refreshes += 1; return { status: 'refreshed', accessToken: 'fresh' } },
  }
  assert.equal((await authenticatedFetch('/api/wrong-owner', undefined, auth, async () => new Response('{}', { status: 403 }))).status, 403)
  assert.equal(refreshes, 0)
  let calls = 0
  assert.equal((await authenticatedFetch('/api/revoked', undefined, auth, async () => { calls += 1; return new Response('{}', { status: 401 }) })).status, 401)
  assert.equal(calls, 2)
  assert.equal(refreshes, 1)
})

test('confirmed sign-out removes protected screens while sign-in preserves the requested URL', () => {
  assert.match(appSource, /if \(authStatus === 'signedOut'\) return <SignIn/)
  assert.match(appSource, /navigate\(\{ name: 'library' \}, true\)/)
  assert.match(appSource, /routeFromLocation\(window\.location\.pathname, window\.location\.search\)/)
  assert.doesNotMatch(appSource, /window\.location\.href|access_token=/)
})

test('account changes remount protected screens and clear account-bound reading sync state', () => {
  assert.match(appSource, /<BookOverview key=\{accountId\}/)
  assert.match(appSource, /<BookDestination key=\{accountId\}/)
  assert.match(appSource, /<VocabularyNotes key=\{accountId\}/)
  assert.match(appSource, /<Library key=\{accountId\}/)
  assert.doesNotMatch(authSource, /if \(session\) migrateLegacyDeviceState\(session\.user\.id\)/)
  assert.match(appSource, /migrateLegacyBookDeviceState\(accountId, value\.id\)/)
  assert.match(appSource, /clearReadingPositionSync\(accountId\)/)
})
