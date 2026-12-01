import { vi } from 'vitest'
import type { Alert } from './alertsApi'

export function jsonResponse(body: unknown, status = 200, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } })
}

export function problem(status: number, title: string, extra: Record<string, unknown> = {}, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify({ type: 'about:blank', title, status, ...extra }), {
    status,
    headers: { 'Content-Type': 'application/problem+json', ...headers },
  })
}

export function sampleAlert(over: Partial<Alert> = {}): Alert {
  return {
    id: 1,
    violationId: 10,
    device: 'press-01',
    characteristic: 'Shaft diameter',
    rule: 1,
    ruleName: 'Beyond 3 sigma',
    severity: 'High',
    value: 25.31,
    raisedAt: '2026-12-01T10:15:30.123456Z',
    state: 'Open',
    acknowledgedBy: null,
    acknowledgedAt: null,
    note: null,
    ...over,
  }
}

export const acknowledged = (over: Partial<Alert> = {}): Alert =>
  sampleAlert({
    state: 'Acknowledged',
    acknowledgedBy: 'https://issuer.example|alice',
    acknowledgedAt: '2026-12-01T11:00:00Z',
    note: 'Checked the gauge',
    ...over,
  })

/** Web storage that records every call, so a test can assert that nothing is ever written. */
export function stubWebStorage() {
  const make = () => ({
    getItem: vi.fn(),
    setItem: vi.fn(),
    removeItem: vi.fn(),
    clear: vi.fn(),
    key: vi.fn(),
    length: 0,
  })
  const localStorage = make()
  const sessionStorage = make()
  vi.stubGlobal('localStorage', localStorage)
  vi.stubGlobal('sessionStorage', sessionStorage)
  return { localStorage, sessionStorage }
}

export function expectNoStorageUse(storages: ReturnType<typeof stubWebStorage>, expectFn: (v: unknown) => { not: { toHaveBeenCalled(): void } }) {
  for (const s of [storages.localStorage, storages.sessionStorage]) {
    expectFn(s.setItem).not.toHaveBeenCalled()
    expectFn(s.getItem).not.toHaveBeenCalled()
  }
}
