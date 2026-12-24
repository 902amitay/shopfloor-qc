// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, render, screen, within } from '@testing-library/react'
import CapabilityPanel from './CapabilityPanel'
import { ApiError } from './alertsApi'
import { parseCapability, type CapabilityApi, type CapabilityRow } from './capabilityApi'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

const row = (over: Partial<CapabilityRow> = {}): CapabilityRow => ({
  device: 'sim-01',
  characteristic: 'HR1',
  lsl: 24.8,
  usl: 25.2,
  sampleCount: 500,
  mean: 25.01,
  sigma: 0.05,
  cp: 1.33,
  cpk: 1.27,
  status: 'marginal',
  ...over,
})

const api = (impl: CapabilityApi['list']): CapabilityApi => ({ list: vi.fn(impl) })

describe('CapabilityPanel', () => {
  it('renders live rows from the API', async () => {
    render(<CapabilityPanel api={api(async () => [row(), row({ characteristic: 'HR2', cpk: 0.8, status: 'incapable' })])} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    const first = await screen.findByTestId('capability-sim-01-HR1')
    expect(within(first).getByText('1.27')).toBeTruthy()
    expect(within(first).getByText('marginal')).toBeTruthy()
    expect(within(screen.getByTestId('capability-sim-01-HR2')).getByText('incapable')).toBeTruthy()
    expect(screen.queryByText(/demo/i)).toBeNull()
  })

  it('explains when no specification limits are configured', async () => {
    render(<CapabilityPanel api={api(async () => [])} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    expect(await screen.findByText(/No specification limits are configured/)).toBeTruthy()
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('shows n/a for undefined indices', async () => {
    render(<CapabilityPanel api={api(async () => [row({ cp: null, cpk: null, sigma: null, status: 'insufficient-data', sampleCount: 1 })])} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    const r = await screen.findByTestId('capability-sim-01-HR1')
    expect(within(r).getAllByText('n/a').length).toBeGreaterThanOrEqual(3)
    expect(within(r).getByText('insufficient data')).toBeTruthy()
  })

  it('shows an error', async () => {
    render(<CapabilityPanel api={api(async () => { throw new ApiError('network', 0, 'x') })} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    expect((await screen.findByRole('alert')).textContent).toContain('could not be reached')
  })

  it('reports an expired session', async () => {
    const onUnauthorized = vi.fn()
    render(<CapabilityPanel api={api(async () => { throw new ApiError('unauthorized', 401, 'x') })} onUnauthorized={onUnauthorized} pollIntervalMs={0} />)
    await vi.waitFor(() => expect(onUnauthorized).toHaveBeenCalled())
  })
})

describe('parseCapability', () => {
  it('parses rows and rejects malformed data', () => {
    expect(parseCapability([{ ...row(), cpk: null }])[0].cpk).toBeNull()
    expect(() => parseCapability({})).toThrow(ApiError)
    expect(() => parseCapability([{ ...row(), status: 'great' }])).toThrow(ApiError)
  })
})
