/** Same-origin session client. The JWT is posted once at login and is never stored in web storage or in this client. */

export const CSRF_HEADER = 'X-CSRF-Token'
export const CSRF_COOKIE = 'sfqc.csrf'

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

function defaultDevFallback(): boolean {
  try {
    return Boolean(import.meta.env && import.meta.env.DEV)
  } catch {
    return false
  }
}

export function createAuthClient(options: AuthClientOptions = {}) {
  const doFetch = options.fetch ?? fetch
  const csrf = options.csrf ?? { current: null }
  const allowDevBearerFallback = options.allowDevBearerFallback ?? defaultDevFallback()
  let devBearer: string | null = null

  function csrfToken(): string | null {
    if (csrf.current) {
      return csrf.current
    }
    return readCookie(CSRF_COOKIE)
  }

  async function parseSession(response: Response): Promise<SessionInfo> {
    const body = (await response.json()) as Partial<SessionInfo>
    if (typeof body.csrfToken === 'string' && body.csrfToken.length > 0) {
      csrf.current = body.csrfToken
    }
    return {
      authenticated: Boolean(body.authenticated),
      role: body.role ?? null,
      expiresAt: body.expiresAt ?? null,
      csrfToken: body.csrfToken ?? csrf.current,
    }
  }

  async function login(token: string): Promise<SessionInfo> {
    const response = await doFetch('/api/v1/session', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token }),
    })
    if (!response.ok) {
      throw new Error(`Login failed (${response.status})`)
    }
    const session = await parseSession(response)
    devBearer = null
    return session
  }

  async function logout(): Promise<SessionInfo> {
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
      throw new Error(`Logout failed (${response.status})`)
    }
    return parseSession(response)
  }

  async function getSession(): Promise<SessionInfo> {
    const response = await doFetch('/api/v1/session', { credentials: 'same-origin' })
    if (!response.ok) {
      throw new Error(`Session lookup failed (${response.status})`)
    }
    return parseSession(response)
  }

  /**
   * Development-only fallback: send a Bearer token from memory. Disabled when `allowDevBearerFallback` is false
   * (the default outside Vite dev). The token is not written to localStorage or sessionStorage.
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

function readCookie(name: string): string | null {
  if (typeof document === 'undefined' || typeof document.cookie !== 'string') {
    return null
  }
  const prefix = `${name}=`
  for (const part of document.cookie.split(';')) {
    const trimmed = part.trim()
    if (trimmed.startsWith(prefix)) {
      return decodeURIComponent(trimmed.slice(prefix.length))
    }
  }
  return null
}
