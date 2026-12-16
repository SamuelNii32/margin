import { createClient, type AuthChangeEvent, type AuthError, type Session } from '@supabase/supabase-js'
import { createSingleFlight, isTemporaryAuthError } from './authenticatedFetch'

const legacyTokenKey = 'margin.supabase.access_token'
const legacyRefreshKey = 'margin.supabase.refresh_token'
const url = import.meta.env?.VITE_SUPABASE_URL as string | undefined
const publishableKey = import.meta.env?.VITE_SUPABASE_ANON_KEY as string | undefined

export const authRequired = import.meta.env?.VITE_AUTH_REQUIRED === 'true'
export const authConfigured = Boolean(url && publishableKey)

export type AuthStatus = 'authenticated' | 'signedOut' | 'unavailable'
export type AuthSnapshot = { status: AuthStatus; userId?: string; message?: string }
export type RefreshResult = { status: 'refreshed'; accessToken: string } | { status: 'signedOut' } | { status: 'unavailable' }

const client = url && publishableKey
  ? createClient(url, publishableKey, {
      auth: { persistSession: true, autoRefreshToken: true, detectSessionInUrl: true },
    })
  : undefined

let currentSession: Session | null = null
let initialization: Promise<AuthSnapshot> | undefined
const authListeners = new Set<(snapshot: AuthSnapshot) => void>()
const tokenListeners = new Set<() => void>()

const snapshotFor = (session: Session | null): AuthSnapshot => session
  ? { status: 'authenticated', userId: session.user.id }
  : { status: 'signedOut' }

const publishSession = (session: Session | null) => {
  const tokenChanged = currentSession?.access_token !== session?.access_token
  currentSession = session
  const snapshot = snapshotFor(session)
  for (const listener of authListeners) listener(snapshot)
  if (tokenChanged) for (const listener of tokenListeners) listener()
}

const legacySubject = (token: string | null) => {
  if (!token) return undefined
  try {
    const payload = token.split('.')[1]
    if (!payload) return undefined
    const normalized = payload.replace(/-/g, '+').replace(/_/g, '/')
    const subject = JSON.parse(atob(normalized))?.sub
    return typeof subject === 'string' && subject.length > 0 ? subject : undefined
  } catch { return undefined }
}

function migrateLegacyDeviceState(userId: string) {
  const writingPrefix = 'margin:vocabulary-writing:'
  const practicePrefix = 'margin:vocabulary-practice:'
  for (let index = 0; index < window.localStorage.length; index += 1) {
    const key = window.localStorage.key(index)
    if (!key) continue
    const writingSuffix = key.startsWith(writingPrefix) ? key.slice(writingPrefix.length) : undefined
    const practiceSuffix = key.startsWith(practicePrefix) ? key.slice(practicePrefix.length) : undefined
    if (writingSuffix && writingSuffix.split(':').length === 3) {
      const next = `${writingPrefix}${userId}:${writingSuffix}`
      if (window.localStorage.getItem(next) === null) window.localStorage.setItem(next, window.localStorage.getItem(key) ?? '')
      window.localStorage.removeItem(key); index -= 1
    } else if (practiceSuffix && practiceSuffix.split(':').length === 1) {
      const next = `${practicePrefix}${userId}:${practiceSuffix}`
      if (window.localStorage.getItem(next) === null) window.localStorage.setItem(next, window.localStorage.getItem(key) ?? '')
      window.localStorage.removeItem(key); index -= 1
    }
  }
}

export function migrateLegacyBookDeviceState(userId: string, bookId: string) {
  const legacyWritingPrefix = `margin:vocabulary-writing:${bookId}:`
  const accountWritingPrefix = `margin:vocabulary-writing:${userId}:${bookId}:`
  for (let index = 0; index < window.localStorage.length; index += 1) {
    const key = window.localStorage.key(index)
    if (!key?.startsWith(legacyWritingPrefix)) continue
    const suffix = key.slice(legacyWritingPrefix.length)
    if (suffix.split(':').length !== 2) continue
    const next = `${accountWritingPrefix}${suffix}`
    if (window.localStorage.getItem(next) === null) window.localStorage.setItem(next, window.localStorage.getItem(key) ?? '')
    window.localStorage.removeItem(key); index -= 1
  }
  const legacyPracticeKey = `margin:vocabulary-practice:${bookId}`
  const practice = window.localStorage.getItem(legacyPracticeKey)
  if (practice !== null) {
    const next = `margin:vocabulary-practice:${userId}:${bookId}`
    if (window.localStorage.getItem(next) === null) window.localStorage.setItem(next, practice)
    window.localStorage.removeItem(legacyPracticeKey)
  }
}

const migrateLegacySession = async (): Promise<{ session: Session | null; error: AuthError | null }> => {
  if (!client) return { session: null, error: null }
  const accessToken = window.localStorage.getItem(legacyTokenKey)
  const refreshToken = window.localStorage.getItem(legacyRefreshKey)
  if (!accessToken || !refreshToken) return { session: null, error: null }

  const attributedUser = legacySubject(accessToken)
  if (attributedUser) migrateLegacyDeviceState(attributedUser)
  const { data, error } = await client.auth.setSession({ access_token: accessToken, refresh_token: refreshToken })
  if (!isTemporaryAuthError(error)) {
    window.localStorage.removeItem(legacyTokenKey)
    window.localStorage.removeItem(legacyRefreshKey)
  }
  return { session: data.session, error }
}

if (client) {
  client.auth.onAuthStateChange((_event: AuthChangeEvent, session: Session | null) => publishSession(session))
}

export function initializeAuth(): Promise<AuthSnapshot> {
  if (!authRequired) return Promise.resolve({ status: 'authenticated', userId: 'local-development' })
  if (!client) return Promise.resolve({ status: 'signedOut', message: 'Supabase sign-in is not configured for this frontend.' })
  if (initialization) return initialization
  const pending: Promise<AuthSnapshot> = (async (): Promise<AuthSnapshot> => {
    const existing = await client.auth.getSession()
    let session = existing.data.session
    let error = existing.error
    if (!session && !error) {
      const migrated = await migrateLegacySession()
      session = migrated.session
      error = migrated.error
    }
    if (error && isTemporaryAuthError(error)) return { status: 'unavailable', message: 'Margin could not reach the sign-in service. Check your connection and try again.' }
    if (error) {
      await client.auth.signOut({ scope: 'local' }).catch(() => undefined)
      publishSession(null)
      return { status: 'signedOut' }
    }
    publishSession(session)
    return snapshotFor(session)
  })()
  initialization ??= pending.finally(() => { initialization = undefined })
  return initialization
}

export async function getAuthorizationHeaders(): Promise<Record<string, string>> {
  if (!authRequired) return {}
  const restored = currentSession ? snapshotFor(currentSession) : await initializeAuth()
  if (restored.status === 'unavailable') throw new Error(restored.message)
  return currentSession?.access_token ? { Authorization: `Bearer ${currentSession.access_token}` } : {}
}

const performRefresh = async (): Promise<RefreshResult> => {
  if (!client) return { status: 'signedOut' }
  const { data, error } = await client.auth.refreshSession()
  if (error && isTemporaryAuthError(error)) return { status: 'unavailable' }
  if (error || !data.session) {
    await client.auth.signOut({ scope: 'local' }).catch(() => undefined)
    publishSession(null)
    return { status: 'signedOut' }
  }
  publishSession(data.session)
  return { status: 'refreshed', accessToken: data.session.access_token }
}

export const refreshSessionAfterUnauthorized = createSingleFlight(performRefresh)

export async function signIn(email: string, password: string) {
  if (!client) throw new Error('Sign-in is not configured for this frontend.')
  const { data, error } = await client.auth.signInWithPassword({ email, password })
  if (error || !data.session) throw new Error(error?.message ?? 'Could not sign in.')
  publishSession(data.session)
}

export async function signOut() {
  if (client) await client.auth.signOut({ scope: 'local' }).catch(() => undefined)
  window.localStorage.removeItem(legacyTokenKey)
  window.localStorage.removeItem(legacyRefreshKey)
  publishSession(null)
}

export const getAuthAccountScope = () => currentSession?.user.id ?? (!authRequired ? 'local-development' : undefined)
export const subscribeAuth = (listener: (snapshot: AuthSnapshot) => void) => {
  authListeners.add(listener)
  return () => authListeners.delete(listener)
}
export const subscribeAccessToken = (listener: () => void) => {
  tokenListeners.add(listener)
  return () => tokenListeners.delete(listener)
}
