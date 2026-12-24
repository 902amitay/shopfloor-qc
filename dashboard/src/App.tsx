import { useCallback, useEffect, useMemo, useState } from 'react'
import { createAuthClient, type SessionInfo } from './auth'
import { createAlertsApi } from './alertsApi'
import AlertsPanel from './AlertsPanel'
import SignIn from './SignIn'
import ChartPanel from './ChartPanel'
import { createChartApi } from './chartApi'
import CapabilityPanel from './CapabilityPanel'
import { createCapabilityApi } from './capabilityApi'

type AuthClient = ReturnType<typeof createAuthClient>

interface AppProps {
  /** The session client. Tests pass one built on a fake `fetch`. */
  auth?: AuthClient
  /** Alert refresh interval in ms (0 turns polling off). */
  pollIntervalMs?: number
}

type SessionState =
  | { status: 'loading' }
  | { status: 'signedOut'; notice: string | null }
  | { status: 'signedIn'; role: string | null; expiresAt: string | null }
  | { status: 'error'; message: string }

function fromSession(session: SessionInfo): SessionState {
  return session.authenticated
    ? { status: 'signedIn', role: session.role, expiresAt: session.expiresAt }
    : { status: 'signedOut', notice: null }
}

export default function App({ auth, pollIntervalMs }: AppProps) {
  const client = useMemo(() => auth ?? createAuthClient(), [auth])
  const alertsApi = useMemo(() => createAlertsApi(client.apiFetch), [client])
  const chartApi = useMemo(() => createChartApi(client.apiFetch), [client])
  const capabilityApi = useMemo(() => createCapabilityApi(client.apiFetch), [client])
  const [session, setSession] = useState<SessionState>({ status: 'loading' })
  const [signOutError, setSignOutError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    client
      .getSession()
      .then((info) => {
        if (!cancelled) {
          setSession(fromSession(info))
        }
      })
      .catch(() => {
        if (!cancelled) {
          setSession({ status: 'error', message: 'The session could not be checked. The server may be unreachable.' })
        }
      })
    return () => {
      cancelled = true
    }
  }, [client])

  const expired = useCallback(() => {
    setSession({ status: 'signedOut', notice: 'Your session has expired or was refused. Sign in again.' })
  }, [])

  async function signOut() {
    setSignOutError(null)
    try {
      await client.logout()
      setSession({ status: 'signedOut', notice: 'You have signed out.' })
    } catch {
      setSignOutError('Sign-out failed. Reload the page and try again.')
    }
  }

  return (
    <main>
      <h1>ShopFloor QC</h1>

      {session.status === 'loading' ? <p role="status">Checking your session…</p> : null}
      {session.status === 'error' ? (
        <p role="alert" className="error">
          {session.message}{' '}
          <button type="button" onClick={() => setSession({ status: 'signedOut', notice: null })}>
            Sign in
          </button>
        </p>
      ) : null}
      {session.status === 'signedOut' ? (
        <SignIn login={client.login} notice={session.notice} onSignedIn={(info) => setSession(fromSession(info))} />
      ) : null}
      {session.status === 'signedIn' ? (
        <>
          <p className="session">
            Signed in{session.role ? <> as <strong>{session.role}</strong></> : null}.{' '}
            <button type="button" onClick={() => void signOut()}>Sign out</button>
          </p>
          {signOutError ? <p role="alert" className="error">{signOutError}</p> : null}
          <ChartPanel api={chartApi} onUnauthorized={expired} />
          <AlertsPanel api={alertsApi} role={session.role} onUnauthorized={expired} pollIntervalMs={pollIntervalMs} />
          <CapabilityPanel api={capabilityApi} onUnauthorized={expired} />
        </>
      ) : null}
    </main>
  )
}
