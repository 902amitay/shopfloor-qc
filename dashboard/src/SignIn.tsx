import { useId, useState, type FormEvent } from 'react'
import type { SessionInfo } from './auth'
import { describeSignInFailure } from './alertsView'

type SignInProps = {
  login: (token: string) => Promise<SessionInfo>
  onSignedIn: (session: SessionInfo) => void
  /** Why the user is looking at this form again, for example an expired session. */
  notice?: string | null
}

/**
 * Posts a JWT once to the same-origin session endpoint. The token lives only in this input while it is typed: it is
 * cleared as soon as the request is sent, never written to web storage, and never logged.
 */
export default function SignIn({ login, onSignedIn, notice = null }: SignInProps) {
  const id = useId()
  const [token, setToken] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const value = token.trim()
    if (value.length === 0) {
      setError('Enter an access token.')
      return
    }
    setBusy(true)
    setError(null)
    setToken('')
    try {
      onSignedIn(await login(value))
    } catch (failure) {
      setError(describeSignInFailure(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section aria-labelledby={`${id}-title`} className="panel">
      <h2 id={`${id}-title`}>Sign in</h2>
      {notice ? <p role="status">{notice}</p> : null}
      <form onSubmit={(e) => void submit(e)} noValidate>
        <p className="note" id={`${id}-help`}>
          Paste a short-lived access token. It is sent once to the server, which keeps your session in an HttpOnly cookie;
          this page does not store it.
        </p>
        <label htmlFor={`${id}-token`}>Access token</label>
        <input
          id={`${id}-token`}
          type="password"
          name="token"
          autoComplete="off"
          spellCheck={false}
          value={token}
          onChange={(e) => setToken(e.target.value)}
          aria-describedby={`${id}-help${error ? ` ${id}-error` : ''}`}
          aria-invalid={error ? true : undefined}
          disabled={busy}
        />
        <button type="submit" disabled={busy}>
          {busy ? 'Signing in…' : 'Sign in'}
        </button>
        {error ? (
          <p role="alert" id={`${id}-error`} className="error">
            {error}
          </p>
        ) : null}
      </form>
    </section>
  )
}
