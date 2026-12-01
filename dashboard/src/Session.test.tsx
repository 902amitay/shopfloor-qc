// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from './App'
import { CSRF_HEADER, createAuthClient } from './auth'
import { acknowledged, expectNoStorageUse, jsonResponse, problem, sampleAlert, stubWebStorage } from './testSupport'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

type Handler = (url: string, init: RequestInit) => Response | Promise<Response>

/** A fake same-origin server: the handler decides each answer; every call is recorded. */
function setup(handler: Handler) {
  const calls: { url: string; init: RequestInit }[] = []
  const fetchSpy = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = String(input)
    calls.push({ url, init })
    return handler(url, init)
  })
  const auth = createAuthClient({ fetch: fetchSpy as unknown as typeof fetch, allowDevBearerFallback: false })
  return { auth, calls, fetchSpy }
}

const session = (role: string | null, csrf: string | null = 'csrf-1') =>
  jsonResponse({ authenticated: role !== null, role, expiresAt: role ? '2026-12-01T20:00:00Z' : null, csrfToken: role ? csrf : null })

const header = (init: RequestInit, name: string) => new Headers(init.headers).get(name)

describe('App sign-in and alerts', () => {
  it('shows the sign-in form, not alerts, when there is no session', async () => {
    const { auth, calls } = setup((url) => (url === '/api/v1/session' ? session(null) : problem(401, 'Unauthorized')))
    render(<App auth={auth} pollIntervalMs={0} />)
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeTruthy()
    expect(screen.queryByRole('heading', { name: 'Alerts' })).toBeNull()
    expect(calls.some((c) => c.url.startsWith('/api/v1/alerts'))).toBe(false)
  })

  it('signs in once, clears the token from the page, and lists alerts without ever touching web storage', async () => {
    const storages = stubWebStorage()
    const user = userEvent.setup()
    const { auth, calls } = setup((url, init) => {
      if (url === '/api/v1/session' && init.method === 'POST') return session('Viewer')
      if (url === '/api/v1/session') return session(null)
      if (url.startsWith('/api/v1/alerts')) return jsonResponse([sampleAlert()])
      return problem(404, 'Not found')
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    const input = (await screen.findByLabelText('Access token')) as HTMLInputElement
    expect(input.type).toBe('password')
    await user.type(input, 'header.payload.signature')
    await user.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('heading', { name: 'Alerts' })).toBeTruthy()
    expect(await screen.findByTestId('alert-1')).toBeTruthy()
    const login = calls.find((c) => c.init.method === 'POST')!
    expect(JSON.parse(login.init.body as string)).toEqual({ token: 'header.payload.signature' })
    expect(document.body.innerHTML).not.toContain('header.payload.signature')
    expect(screen.getByText('Viewer')).toBeTruthy()
    // A Viewer gets the list without any acknowledge control.
    expect(screen.queryByRole('button', { name: /Acknowledge/ })).toBeNull()
    expectNoStorageUse(storages, expect)
  })

  it.each([
    [401, /token was rejected/],
    [403, /refused for this page origin/],
    [404, /not enabled on this server/],
    [429, /Too many sign-in attempts/],
  ])('explains a %i from sign-in', async (status, message) => {
    const user = userEvent.setup()
    const { auth } = setup((url, init) => (url === '/api/v1/session' && init.method === 'POST' ? problem(status, 'x') : session(null)))
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.type(await screen.findByLabelText('Access token'), 'abc')
    await user.click(screen.getByRole('button', { name: 'Sign in' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(message)
    expect((screen.getByLabelText('Access token') as HTMLInputElement).value).toBe('')
  })

  it('reports a network failure on sign-in', async () => {
    const user = userEvent.setup()
    let down = false
    const { auth } = setup((url, init) => {
      if (url === '/api/v1/session' && init.method === 'POST') {
        down = true
        throw new TypeError('Failed to fetch')
      }
      return session(null)
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.type(await screen.findByLabelText('Access token'), 'abc')
    await user.click(screen.getByRole('button', { name: 'Sign in' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(/could not be reached/)
    expect(down).toBe(true)
  })

  it('asks for a token before sending an empty form', async () => {
    const user = userEvent.setup()
    const { auth, calls } = setup(() => session(null))
    render(<App auth={auth} pollIntervalMs={0} />)
    await screen.findByLabelText('Access token')
    await user.click(screen.getByRole('button', { name: 'Sign in' }))
    expect((await screen.findByRole('alert')).textContent).toBe('Enter an access token.')
    expect(calls.filter((c) => c.init.method === 'POST')).toHaveLength(0)
  })

  it('shows the session check failing instead of hanging', async () => {
    const { auth } = setup(() => {
      throw new TypeError('Failed to fetch')
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    expect((await screen.findByRole('alert')).textContent).toMatch(/session could not be checked/)
  })

  it('acknowledges after a reload with the CSRF token from GET /session and never sends an acknowledger', async () => {
    const user = userEvent.setup()
    const { auth, calls } = setup((url, init) => {
      if (url === '/api/v1/session') return session('QualityEngineer', 'csrf-after-reload')
      if (url === '/api/v1/alerts/1/acknowledge' && init.method === 'POST') return jsonResponse(acknowledged({ note: 'ok' }))
      if (url.startsWith('/api/v1/alerts')) return jsonResponse([sampleAlert()])
      return problem(404, 'Not found')
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.click(await screen.findByRole('button', { name: /^Acknowledge alert 1,/ }))
    await user.type(screen.getByLabelText('Note (optional)'), 'ok')
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    expect(await screen.findByText(/Alert 1 is acknowledged/)).toBeTruthy()

    const post = calls.find((c) => c.url === '/api/v1/alerts/1/acknowledge')!
    expect(header(post.init, CSRF_HEADER)).toBe('csrf-after-reload')
    expect(post.init.credentials).toBe('same-origin')
    expect(header(post.init, 'Authorization')).toBeNull()
    expect(JSON.parse(post.init.body as string)).toEqual({ note: 'ok' })
    // GETs need no CSRF header.
    const get = calls.find((c) => c.url.startsWith('/api/v1/alerts?'))!
    expect(header(get.init, CSRF_HEADER)).toBeNull()
  })

  it('returns to sign-in with a notice when the session expires while acknowledging', async () => {
    const user = userEvent.setup()
    const { auth } = setup((url, init) => {
      if (url === '/api/v1/session') return session('QualityEngineer')
      if (init.method === 'POST') return problem(401, 'Unauthorized')
      return jsonResponse([sampleAlert()])
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.click(await screen.findByRole('button', { name: /^Acknowledge alert 1,/ }))
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeTruthy()
    expect(screen.getByRole('status').textContent).toMatch(/session has expired/)
    expect(screen.queryByRole('heading', { name: 'Alerts' })).toBeNull()
  })

  it('returns to sign-in when the alert list answers 401', async () => {
    const { auth } = setup((url) => (url === '/api/v1/session' ? session('Viewer') : problem(401, 'Unauthorized')))
    render(<App auth={auth} pollIntervalMs={0} />)
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeTruthy()
  })

  it('signs out through the logout endpoint with the CSRF token', async () => {
    const user = userEvent.setup()
    const { auth, calls } = setup((url) => {
      if (url === '/api/v1/session/logout') return session(null)
      if (url === '/api/v1/session') return session('Admin', 'csrf-9')
      return jsonResponse([])
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.click(await screen.findByRole('button', { name: 'Sign out' }))
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeTruthy()
    const logout = calls.find((c) => c.url === '/api/v1/session/logout')!
    expect(logout.init.method).toBe('POST')
    expect(header(logout.init, CSRF_HEADER)).toBe('csrf-9')
    await waitFor(() => expect(screen.getByRole('status').textContent).toMatch(/signed out/))
  })

  it('keeps the user signed in and says so when sign-out fails', async () => {
    const user = userEvent.setup()
    const { auth } = setup((url) => {
      if (url === '/api/v1/session/logout') return problem(403, 'Forbidden')
      if (url === '/api/v1/session') return session('Admin')
      return jsonResponse([])
    })
    render(<App auth={auth} pollIntervalMs={0} />)
    await user.click(await screen.findByRole('button', { name: 'Sign out' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(/Sign-out failed/)
    expect(screen.getByRole('heading', { name: 'Alerts' })).toBeTruthy()
  })
})
