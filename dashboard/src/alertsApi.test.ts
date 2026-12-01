import { afterEach, describe, expect, it, vi } from 'vitest'
import { CSRF_HEADER, createAuthClient } from './auth'
import { ApiError, buildAlertsUrl, createAlertsApi, parseAlert } from './alertsApi'
import { acknowledged, expectNoStorageUse, jsonResponse, problem, sampleAlert, stubWebStorage } from './testSupport'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('buildAlertsUrl', () => {
  it('has no query string without filters', () => {
    expect(buildAlertsUrl()).toBe('/api/v1/alerts')
  })

  it('maps every filter to the API parameter and encodes values', () => {
    const url = buildAlertsUrl({ state: 'Open', device: 'press-01', from: '2026-12-01T00:00:00.000Z', to: '2026-12-02T00:00:00.000Z', limit: 50 })
    const params = new URL(url, 'http://x').searchParams
    expect(params.get('state')).toBe('Open')
    expect(params.get('device')).toBe('press-01')
    expect(params.get('from')).toBe('2026-12-01T00:00:00.000Z')
    expect(params.get('to')).toBe('2026-12-02T00:00:00.000Z')
    expect(params.get('limit')).toBe('50')
    expect(url.startsWith('/api/v1/alerts?')).toBe(true)
  })
})

describe('parseAlert', () => {
  it('accepts a full alert and nulls absent acknowledgement fields', () => {
    expect(parseAlert({ ...sampleAlert(), acknowledgedBy: undefined })).toEqual(sampleAlert())
  })

  it('rejects malformed alerts', () => {
    expect(() => parseAlert(null)).toThrow(ApiError)
    expect(() => parseAlert({ ...sampleAlert(), id: '1' })).toThrow(ApiError)
    expect(() => parseAlert({ ...sampleAlert(), state: 'Closed' })).toThrow(ApiError)
    expect(() => parseAlert({ ...sampleAlert(), device: 7 })).toThrow(ApiError)
  })
})

describe('alerts client', () => {
  it('lists alerts with a same-origin GET and the filters', async () => {
    const fetchSpy = vi.fn().mockResolvedValue(jsonResponse([sampleAlert(), acknowledged({ id: 2 })]))
    const api = createAlertsApi(fetchSpy)
    const list = await api.list({ state: 'Open', limit: 5 })
    expect(list.map((a) => a.id)).toEqual([1, 2])
    expect(fetchSpy.mock.calls[0][0]).toBe('/api/v1/alerts?state=Open&limit=5')
    expect(fetchSpy.mock.calls[0][1].method).toBeUndefined()
  })

  it('sends the CSRF header and the session cookie on acknowledge, and a note but no acknowledger', async () => {
    const storages = stubWebStorage()
    const fetchSpy = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ authenticated: true, role: 'QualityEngineer', expiresAt: '2026-12-01T20:00:00Z', csrfToken: 'csrf-1' }))
      .mockResolvedValueOnce(jsonResponse(acknowledged({ id: 7, note: 'ok' })))
    const auth = createAuthClient({ fetch: fetchSpy, allowDevBearerFallback: false })
    const api = createAlertsApi(auth.apiFetch)

    const result = await api.acknowledge(7, 'ok')

    expect(result.state).toBe('Acknowledged')
    // The first call recovers the CSRF token after a "reload"; the second is the acknowledge itself.
    expect(fetchSpy.mock.calls[0][0]).toBe('/api/v1/session')
    const [url, init] = fetchSpy.mock.calls[1]
    expect(url).toBe('/api/v1/alerts/7/acknowledge')
    expect(init.method).toBe('POST')
    expect(init.credentials).toBe('same-origin')
    const headers = init.headers as Headers
    expect(headers.get(CSRF_HEADER)).toBe('csrf-1')
    expect(headers.get('Content-Type')).toBe('application/json')
    expect(headers.has('Authorization')).toBe(false)
    expect(JSON.parse(init.body as string)).toEqual({ note: 'ok' })
    expectNoStorageUse(storages, expect)
  })

  it('sends an empty object when there is no note', async () => {
    const fetchSpy = vi.fn().mockResolvedValue(jsonResponse(acknowledged()))
    await createAlertsApi(fetchSpy).acknowledge(1, null)
    expect(JSON.parse(fetchSpy.mock.calls[0][1].body as string)).toEqual({})
  })

  it('never builds a request for an invalid id', async () => {
    const fetchSpy = vi.fn()
    await expect(createAlertsApi(fetchSpy).acknowledge(0, null)).rejects.toMatchObject({ kind: 'notFound' })
    await expect(createAlertsApi(fetchSpy).acknowledge(1.5, null)).rejects.toMatchObject({ kind: 'notFound' })
    expect(fetchSpy).not.toHaveBeenCalled()
  })

  it.each([
    [401, 'unauthorized'],
    [403, 'forbidden'],
    [404, 'notFound'],
    [409, 'conflict'],
    [500, 'server'],
    [502, 'network'],
    [503, 'network'],
    [504, 'network'],
  ] as const)('maps status %i to %s', async (status, kind) => {
    const api = createAlertsApi(vi.fn().mockResolvedValue(problem(status, 'Problem')))
    await expect(api.acknowledge(1, null)).rejects.toMatchObject({ name: 'ApiError', kind, status })
    await expect(api.list()).rejects.toMatchObject({ kind, status })
  })

  it('keeps the validation errors of a 400', async () => {
    const api = createAlertsApi(vi.fn().mockResolvedValue(problem(400, 'Validation', { errors: { note: ['Too long.'], limit: ['Bad.'] } })))
    const error = await api.acknowledge(1, 'x').catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).kind).toBe('validation')
    expect((error as ApiError).errors).toEqual({ note: ['Too long.'], limit: ['Bad.'] })
  })

  it('reads Retry-After on a 429 and ignores a malformed value', async () => {
    const limited = createAlertsApi(vi.fn().mockResolvedValue(problem(429, 'Too many', {}, { 'Retry-After': '17' })))
    await expect(limited.list()).rejects.toMatchObject({ kind: 'rateLimited', retryAfterSeconds: 17 })
    const odd = createAlertsApi(vi.fn().mockResolvedValue(problem(429, 'Too many', {}, { 'Retry-After': 'soon' })))
    await expect(odd.list()).rejects.toMatchObject({ kind: 'rateLimited', retryAfterSeconds: null })
  })

  it('treats nginx 502/503/504, including a non-JSON HTML body, as a network failure', async () => {
    const html = new Response('<html>Bad gateway</html>', { status: 502, headers: { 'Content-Type': 'text/html' } })
    await expect(createAlertsApi(vi.fn().mockResolvedValue(html)).list()).rejects.toMatchObject({
      kind: 'network',
      status: 502,
      message: 'The server could not be reached.',
    })
    for (const status of [502, 503, 504]) {
      const api = createAlertsApi(vi.fn().mockResolvedValue(problem(status, 'Unavailable')))
      await expect(api.list()).rejects.toMatchObject({ kind: 'network', status })
      await expect(api.acknowledge(1, null)).rejects.toMatchObject({ kind: 'network', status })
    }
  })

  it('reports a network failure as a network error', async () => {
    const api = createAlertsApi(vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))
    await expect(api.list()).rejects.toMatchObject({ kind: 'network', status: 0 })
    await expect(api.acknowledge(1, null)).rejects.toMatchObject({ kind: 'network' })
  })

  it('rejects a success response that is not an alert list', async () => {
    await expect(createAlertsApi(vi.fn().mockResolvedValue(jsonResponse({ nope: true }))).list()).rejects.toMatchObject({ kind: 'invalid' })
    await expect(createAlertsApi(vi.fn().mockResolvedValue(new Response('not json', { status: 200 }))).list()).rejects.toMatchObject({ kind: 'invalid' })
    await expect(createAlertsApi(vi.fn().mockResolvedValue(jsonResponse([{ id: 1 }]))).list()).rejects.toMatchObject({ kind: 'invalid' })
  })

  it('lets an abort through so a superseded request is not shown as an error', async () => {
    const abort = new DOMException('Aborted', 'AbortError')
    await expect(createAlertsApi(vi.fn().mockRejectedValue(abort)).list()).rejects.toBe(abort)
  })
})
