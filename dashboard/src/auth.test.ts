import { afterEach, describe, expect, it, vi } from 'vitest'
import { CSRF_HEADER, createAuthClient } from './auth'

function spyStorage() {
  return {
    getItem: vi.fn(),
    setItem: vi.fn(),
    removeItem: vi.fn(),
    clear: vi.fn(),
    key: vi.fn(),
    length: 0,
  }
}

function stubWebStorage() {
  const localStorage = spyStorage()
  const sessionStorage = spyStorage()
  vi.stubGlobal('localStorage', localStorage)
  vi.stubGlobal('sessionStorage', sessionStorage)
  return { localStorage, sessionStorage }
}

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('auth client', () => {
  it('logs in by posting the JWT once, keeps only the CSRF token in memory, and never writes web storage', async () => {
    const { localStorage, sessionStorage } = stubWebStorage()
    const fetchSpy = vi.fn()
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ authenticated: false, role: null, expiresAt: null, csrfToken: null }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ authenticated: true, role: 'QualityEngineer', expiresAt: '2026-12-01T20:00:00Z', csrfToken: 'csrf-1' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
    const client = createAuthClient({ fetch: fetchSpy, allowDevBearerFallback: false })

    const session = await client.login('header.payload.signature')

    expect(session.authenticated).toBe(true)
    expect(session.csrfToken).toBe('csrf-1')
    expect(client.csrfToken()).toBe('csrf-1')
    expect(fetchSpy.mock.calls[0][0]).toBe('/api/v1/session')
    expect(fetchSpy.mock.calls[0][1].method).toBeUndefined()
    const body = JSON.parse(String(fetchSpy.mock.calls[1][1].body)) as { token: string }
    expect(body.token).toBe('header.payload.signature')
    expect(fetchSpy.mock.calls[1][1].credentials).toBe('same-origin')
    expect(fetchSpy.mock.calls[1][1].method).toBe('POST')
    expect(localStorage.setItem).not.toHaveBeenCalled()
    expect(sessionStorage.setItem).not.toHaveBeenCalled()
    expect(localStorage.getItem).not.toHaveBeenCalled()
    expect(sessionStorage.getItem).not.toHaveBeenCalled()
  })

  it('sends the CSRF header on mutations and still writes nothing to web storage', async () => {
    const { localStorage, sessionStorage } = stubWebStorage()
    const fetchSpy = vi.fn().mockResolvedValue(new Response('[]', { status: 200 }))
    const client = createAuthClient({ fetch: fetchSpy, allowDevBearerFallback: false, csrf: { current: 'csrf-1' } })

    await client.apiFetch('/api/v1/alerts/1/acknowledge', { method: 'POST', body: '{}' })

    const headers = new Headers(fetchSpy.mock.calls[0][1].headers)
    expect(headers.get(CSRF_HEADER)).toBe('csrf-1')
    expect(fetchSpy.mock.calls[0][1].credentials).toBe('same-origin')
    expect(localStorage.setItem).not.toHaveBeenCalled()
    expect(sessionStorage.setItem).not.toHaveBeenCalled()
  })

  it('recovers the CSRF token from GET /session after a reload and sends it on mutations', async () => {
    const { localStorage, sessionStorage } = stubWebStorage()
    const fetchSpy = vi.fn()
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ authenticated: true, role: 'QualityEngineer', expiresAt: '2026-12-01T20:00:00Z', csrfToken: 'csrf-reloaded' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(new Response('[]', { status: 200 }))
    const client = createAuthClient({ fetch: fetchSpy, allowDevBearerFallback: false, csrf: { current: null } })

    await client.apiFetch('/api/v1/alerts/1/acknowledge', { method: 'POST', body: '{}' })

    expect(fetchSpy.mock.calls[0][0]).toBe('/api/v1/session')
    expect(fetchSpy.mock.calls[0][1].credentials).toBe('same-origin')
    const headers = new Headers(fetchSpy.mock.calls[1][1].headers)
    expect(headers.get(CSRF_HEADER)).toBe('csrf-reloaded')
    expect(client.csrfToken()).toBe('csrf-reloaded')
    expect(localStorage.setItem).not.toHaveBeenCalled()
    expect(sessionStorage.setItem).not.toHaveBeenCalled()
    expect(localStorage.getItem).not.toHaveBeenCalled()
    expect(sessionStorage.getItem).not.toHaveBeenCalled()
  })

  it('recovers the CSRF token before logout after a reload', async () => {
    const fetchSpy = vi.fn()
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ authenticated: true, role: 'Viewer', expiresAt: '2026-12-01T20:00:00Z', csrfToken: 'csrf-reloaded' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ authenticated: false, role: null, expiresAt: null, csrfToken: null }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
    const client = createAuthClient({ fetch: fetchSpy, allowDevBearerFallback: false, csrf: { current: null } })

    await client.logout()

    expect(fetchSpy.mock.calls[0][0]).toBe('/api/v1/session')
    const headers = new Headers(fetchSpy.mock.calls[1][1].headers)
    expect(headers.get(CSRF_HEADER)).toBe('csrf-reloaded')
    expect(fetchSpy.mock.calls[1][1].method).toBe('POST')
    expect(client.csrfToken()).toBeNull()
  })

  it('disables the dev-token fallback outside Development and never writes web storage', () => {
    const { localStorage, sessionStorage } = stubWebStorage()
    const client = createAuthClient({ allowDevBearerFallback: false })

    expect(() => client.useDevBearerToken('header.payload.signature')).toThrow(
      /dev-token fallback is disabled outside Development/,
    )
    expect(localStorage.setItem).not.toHaveBeenCalled()
    expect(sessionStorage.setItem).not.toHaveBeenCalled()
  })
})
