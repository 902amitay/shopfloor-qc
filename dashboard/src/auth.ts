/** Same-origin session client. The JWT is posted once at login and is never stored in web storage or in this client. */

export const CSRF_HEADER = 'X-CSRF-Token'

/** A failed session call. `status` is the HTTP status, or 0 when the request never completed (network error). */
export class SessionError extends Error {
  status: number
  constructor(message: string, status: number) {
    super(message)
    this.name = 'SessionError'
    this.status = status
  }
}

export type SessionInfo = {
  authenticated: boolean
  role: string | null
  expiresAt: string | null
  csrfToken: string | null
}

export type AuthClientOptions = {
  fetch?: typeof fetch
  /** When true, `useDevBearerToken` keeps a token in memory for Authorization. Always false outside Vite dev. */
  allowDevBearerFallback?: boolean
  /** In-memory CSRF token. Never write this to localStorage or sessionStorage. */
  csrf?: { current: string | null }
}

function isViteDev(): boolean {
  try {
    return Boolean(import.meta.env && import.meta.env.DEV)
  } catch {
    return false
  }
}

export function createAuthClient(options: AuthClientOptions = {}) {
  const doFetch = options.fetch ?? fetch
  const csrf = options.csrf ?? { current: null }
  // Even an explicit true is ignored when the production bundle compiles `import.meta.env.DEV` to false.
  const allowDevBearerFallback = isViteDev() && (options.allowDevBearerFallback ?? true)
  let devBearer: string | null = null

  function csrfToken(): string | null {
    return csrf.current
  }

  async function parseSession(response: Response): Promise<SessionInfo> {
    const body = (await response.json()) as Partial<SessionInfo>
    if (typeof body.csrfToken === 'string' && body.csrfToken.length > 0) {
      csrf.current = body.csrfToken
    } else if (body.authenticated === false) {
      csrf.current = null
    }
    return {
      authenticated: Boolean(body.authenticated),
      role: body.role ?? null,
      expiresAt: body.expiresAt ?? null,
      csrfToken: body.csrfToken ?? csrf.current,
    }
  }

  async function getSession(): Promise<SessionInfo> {
    const response = await doFetch('/api/v1/session', { credentials: 'same-origin' })
    if (!response.ok) {
      throw new SessionError(`Session lookup failed (${response.status})`, response.status)
    }
    return parseSession(response)
  }

  /** After a reload the in-memory CSRF token is gone; recover it from GET /session (the Path=/api cookie is not visible to the page). */
  async function ensureCsrf(): Promise<string | null> {
    if (csrf.current) {
      return csrf.current
    }
    try {
      await getSession()
    } catch {
      // The upcoming request fails with 403 if a CSRF token was required.
    }
    return csrf.current
  }

  async function login(token: string): Promise<SessionInfo> {
    await ensureCsrf()
    const headers: Record<string, string> = { 'Content-Type': 'application/json' }
    const existing = csrfToken()
    if (existing) {
      headers[CSRF_HEADER] = existing
    }
    const response = await doFetch('/api/v1/session', {
      method: 'POST',
      credentials: 'same-origin',
      headers,
      body: JSON.stringify({ token }),
    })
    if (!response.ok) {
      throw new SessionError(`Login failed (${response.status})`, response.status)
    }
    const session = await parseSession(response)
    devBearer = null
    return session
  }

  async function logout(): Promise<SessionInfo> {
    await ensureCsrf()
    const headers: Record<string, string> = {}
    const token = csrfToken()
    if (token) {
      headers[CSRF_HEADER] = token
    }
    const response = await doFetch('/api/v1/session/logout', {
      method: 'POST',
      credentials: 'same-origin',
      headers,
    })
    csrf.current = null
    devBearer = null
    if (!response.ok) {
      throw new SessionError(`Logout failed (${response.status})`, response.status)
    }
    return parseSession(response)
  }

  /**
   * Development-only fallback: send a Bearer token from memory. Disabled when `allowDevBearerFallback` is false
   * or when the bundle is not a Vite dev build. The token is not written to localStorage or sessionStorage.
   */
  function useDevBearerToken(token: string): void {
    if (!allowDevBearerFallback) {
      throw new Error('The dev-token fallback is disabled outside Development.')
    }
    devBearer = token
  }

  async function apiFetch(input: RequestInfo | URL, init: RequestInit = {}): Promise<Response> {
    const headers = new Headers(init.headers)
    const method = (init.method ?? 'GET').toUpperCase()
    const safe = method === 'GET' || method === 'HEAD' || method === 'OPTIONS' || method === 'TRACE'
    if (!safe) {
      await ensureCsrf()
      const token = csrfToken()
      if (token && !headers.has(CSRF_HEADER)) {
        headers.set(CSRF_HEADER, token)
      }
    }
    if (devBearer && !headers.has('Authorization')) {
      headers.set('Authorization', `Bearer ${devBearer}`)
    }
    return doFetch(input, { ...init, credentials: init.credentials ?? 'same-origin', headers })
  }

  return { login, logout, getSession, useDevBearerToken, apiFetch, csrfToken }
}
