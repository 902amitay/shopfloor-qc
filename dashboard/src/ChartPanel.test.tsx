// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import ChartPanel from './ChartPanel'
import ControlChart, { ticks } from './ControlChart'
import { ApiError } from './alertsApi'
import { chartUrl, parseChart, parseDevices, type ChartApi, type ChartData, type Device } from './chartApi'

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
})

const devices: Device[] = [
  { device: 'sim-01', state: 'Connected', characteristics: ['HR1', 'HR2'] },
  { device: 'sim-02', state: 'Connected', characteristics: ['TEMP'] },
]

function chart(over: Partial<ChartData> = {}): ChartData {
  const start = Date.UTC(2026, 11, 24, 10, 0, 0)
  const values = [25.01, 25.03, 24.99, 25.2, 25.02, 25.0]
  return {
    device: 'sim-01',
    characteristic: 'HR1',
    status: 'out-of-control',
    limits: { source: 'frozen', center: 25.0, sigma: 0.05, ucl: 25.15, lcl: 24.85, mrUcl: 0.18, baselineSize: 25, establishedAt: null },
    points: values.map((value, i) => ({
      timestamp: new Date(start + i * 1000).toISOString(),
      value,
      movingRange: i === 0 ? null : Math.abs(value - values[i - 1]),
      rules: i === 3 ? [1] : [],
    })),
    ...over,
  }
}

function fakeApi(over: Partial<ChartApi> = {}) {
  return {
    listDevices: vi.fn<ChartApi['listDevices']>().mockResolvedValue(devices),
    getChart: vi.fn<ChartApi['getChart']>().mockImplementation(async (device, characteristic) => chart({ device, characteristic })),
    ...over,
  }
}

describe('ChartPanel', () => {
  it('loads devices, selects the first device and characteristic, and draws the chart', async () => {
    const api = fakeApi()
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    const svg = await screen.findByTestId('control-chart')
    expect(api.getChart).toHaveBeenCalledWith('sim-01', 'HR1', 100)
    expect((screen.getByLabelText('Device') as HTMLSelectElement).value).toBe('sim-01')
    expect((screen.getByLabelText('Characteristic') as HTMLSelectElement).value).toBe('HR1')
    expect(within(within(svg).getByTestId('i-panel')).getByTestId('line-UCL')).toBeTruthy()
    expect(within(within(svg).getByTestId('i-panel')).getByTestId('line-CL')).toBeTruthy()
    expect(within(within(svg).getByTestId('i-panel')).getByTestId('line-LCL')).toBeTruthy()
    expect(within(within(svg).getByTestId('mr-panel')).getByTestId('line-UCL')).toBeTruthy()
    expect(within(svg).getAllByTestId('violation-marker')).toHaveLength(1)
    expect(within(svg).getByTestId('mr-panel')).toBeTruthy()
    expect(screen.getByTestId('chart-status').textContent).toBe('Out of control')
    expect(svg.getAttribute('aria-label')).toContain('6 points, 1 with rule violations')
  })

  it('switches characteristic and device', async () => {
    const user = userEvent.setup()
    const api = fakeApi()
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    await screen.findByTestId('control-chart')
    await user.selectOptions(screen.getByLabelText('Characteristic'), 'HR2')
    await waitFor(() => expect(api.getChart).toHaveBeenCalledWith('sim-01', 'HR2', 100))
    await user.selectOptions(screen.getByLabelText('Device'), 'sim-02')
    await waitFor(() => expect(api.getChart).toHaveBeenCalledWith('sim-02', 'TEMP', 100))
    await waitFor(() => expect((screen.getByLabelText('Characteristic') as HTMLSelectElement).value).toBe('TEMP'))
  })

  it('shows an empty state when there are no devices', async () => {
    const api = fakeApi({ listDevices: vi.fn<ChartApi['listDevices']>().mockResolvedValue([]) })
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    expect(await screen.findByText('No devices have reported data yet.')).toBeTruthy()
    expect(api.getChart).not.toHaveBeenCalled()
  })

  it('shows an empty state when the characteristic has no measurements', async () => {
    const api = fakeApi({ getChart: vi.fn<ChartApi['getChart']>().mockResolvedValue(chart({ points: [], limits: null, status: 'baseline-pending' })) })
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    expect(await screen.findByText('No measurements recorded yet for sim-01 HR1.')).toBeTruthy()
    expect(screen.queryByTestId('control-chart')).toBeNull()
  })

  it('shows an error when the chart cannot be loaded', async () => {
    const api = fakeApi({ getChart: vi.fn<ChartApi['getChart']>().mockRejectedValue(new ApiError('network', 0, 'The server could not be reached.')) })
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    expect((await screen.findByRole('alert')).textContent).toContain('could not be reached')
  })

  it('reports an expired session', async () => {
    const onUnauthorized = vi.fn()
    const api = fakeApi({ listDevices: vi.fn<ChartApi['listDevices']>().mockRejectedValue(new ApiError('unauthorized', 401, 'no')) })
    render(<ChartPanel api={api} onUnauthorized={onUnauthorized} pollIntervalMs={0} />)
    await waitFor(() => expect(onUnauthorized).toHaveBeenCalled())
  })

  it('refreshes periodically', async () => {
    vi.useFakeTimers()
    const api = fakeApi()
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={5000} />)
    for (let i = 0; i < 5; i++) {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(10)
      })
    }
    const before = vi.mocked(api.getChart).mock.calls.length
    expect(before).toBeGreaterThan(0)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000)
    })
    expect(vi.mocked(api.getChart).mock.calls.length).toBeGreaterThan(before)
  })

  it('draws points without limits while the baseline is pending', async () => {
    const api = fakeApi({ getChart: vi.fn<ChartApi['getChart']>().mockResolvedValue(chart({ limits: null, status: 'baseline-pending' })) })
    render(<ChartPanel api={api} onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    const svg = await screen.findByTestId('control-chart')
    expect(within(svg).queryByTestId('line-UCL')).toBeNull()
    expect(screen.getByText('Not established yet')).toBeTruthy()
  })
})

describe('ControlChart helpers and parsing', () => {
  it('computes nice ticks', () => {
    expect(ticks(24.8, 25.2, 4)).toEqual([24.8, 24.9, 25, 25.1, 25.2])
  })

  it('omits the moving-range panel when no moving ranges are present', () => {
    const data = chart()
    data.points = data.points.map((p) => ({ ...p, movingRange: null }))
    render(<ControlChart chart={data} />)
    expect(screen.queryByTestId('mr-panel')).toBeNull()
  })

  it('parses API responses and rejects malformed ones', () => {
    expect(parseDevices([{ device: 'sim-01', state: 'Connected', characteristics: ['HR1', 3] }])).toEqual([
      { device: 'sim-01', state: 'Connected', characteristics: ['HR1'] },
    ])
    const parsed = parseChart({
      device: 'sim-01',
      characteristic: 'HR1',
      status: 'in-control',
      limits: { source: 'frozen', center: 25, sigma: 0.05, ucl: 25.15, lcl: 24.85, mrUcl: 0.18, baselineSize: 25 },
      points: [{ timestamp: '2026-12-24T10:00:00Z', value: 25.01, movingRange: null, rules: [] }],
    })
    expect(parsed.limits?.ucl).toBe(25.15)
    expect(parsed.points[0].movingRange).toBeNull()
    expect(() => parseChart({ device: 'x' })).toThrow(ApiError)
    expect(chartUrl('sim 01', 'HR/1')).toBe('/api/v1/devices/sim%2001/characteristics/HR%2F1/chart?limit=100')
  })
})
