import { useState } from 'react'
import { authConfigured, signIn } from '../auth'

export function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const submit = async (event: React.FormEvent) => {
    event.preventDefault(); setBusy(true); setError('')
    try { await signIn(email, password); onSignedIn() } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not sign in.') } finally { setBusy(false) }
  }
  return <main className="shell auth-shell"><section className="auth-card"><p className="eyebrow">Margin</p><h1>Welcome back</h1><p>Sign in to open your private library.</p>
    {!authConfigured && <div className="notice error" role="alert">Supabase sign-in is not configured for this frontend.</div>}
    <form onSubmit={submit}><label className="field"><span>Email</span><input type="email" autoComplete="email" value={email} onChange={event => setEmail(event.target.value)} required /></label><label className="field"><span>Password</span><input type="password" autoComplete="current-password" value={password} onChange={event => setPassword(event.target.value)} required /></label>{error && <div className="notice error" role="alert">{error}</div>}<button className="primary" disabled={busy || !authConfigured}>{busy ? 'Signing in…' : 'Sign in'}</button></form>
  </section></main>
}
