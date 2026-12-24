import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { ApiError } from './alertsApi'
import { formatUtc } from './alertsView'
import { CHART_POINT_LIMIT, type ChartApi, type ChartData, type Device } from './chartApi'
import ControlChart, { RULE_LABELS } from './ControlChart'

type ChartPanelProps = {
  api: ChartApi
  onUnauthorized: () => void
  /** Refresh interval in ms. 0 turns periodic refresh off. */
  pollIntervalMs?: number
}

function describe(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.kind) {
      case 'notFound':
        return 'This device or characteristic is no longer available. Refresh the device list.'
      case 'forbidden':
        return 'The server refused this request. Your role may not allow reading chart data.'
      case 'rateLimited':
        return 'Too many requests. The chart will refresh again shortly.'
      case 'network':
        return 'The server could not be reached. Check the connection and try again.'
      default:
        return error.message
    }
  }
  return 'Could not load the chart.'
}

const STATUS_TEXT: Record<string, string> = {
  'in-control': 'In control',
  'out-of-control': 'Out of control',
  'baseline-pending': 'Baseline pending',
}

export default function ChartPanel({ api, onUnauthorized, pollIntervalMs = 15_000 }: ChartPanelProps) {
  const id = useId()
  const [devices, setDevices] = useState<Device[] | null>(null)
  const [devicesError, setDevicesError] = useState<string | null>(null)
  const [device, setDevice] = useState('')
  const [characteristic, setCharacteristic] = useState('')
  const [chart, setChart] = useState<ChartData | null>(null)
  const [chartError, setChartError] = useState<string | null>(null)
  const [updatedAt, setUpdatedAt] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)

  const requestId = useRef(0)
  const onUnauthorizedRef = useRef(onUnauthorized)
  useEffect(() => {
    onUnauthorizedRef.current = onUnauthorized
  }, [onUnauthorized])

  const handleError = useCallback((error: unknown, set: (m: string) => void) => {
    if (error instanceof ApiError && error.kind === 'unauthorized') {
      onUnauthorizedRef.current()
      return
    }
    set(describe(error))
  }, [])

  const loadDevices = useCallback(async () => {
    try {
      const list = await api.listDevices()
      setDevices(list)
      setDevicesError(null)
      setDevice((current) => (current && list.some((d) => d.device === current) ? current : (list[0]?.device ?? '')))
    } catch (error) {
      handleError(error, setDevicesError)
    }
  }, [api, handleError])

  useEffect(() => {
    const first = setTimeout(() => void loadDevices(), 0)
    return () => clearTimeout(first)
  }, [loadDevices, reloadKey])

  const characteristics = devices?.find((d) => d.device === device)?.characteristics ?? []
  useEffect(() => {
    if (devices === null) return
    setCharacteristic((current) => (current && characteristics.includes(current) ? current : (characteristics[0] ?? '')))
    // characteristics is derived from devices and device
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [devices, device])

  const loadChart = useCallback(async () => {
    if (!device || !characteristic) return
    const mine = ++requestId.current
    try {
      const data = await api.getChart(device, characteristic, CHART_POINT_LIMIT)
      if (mine !== requestId.current) return
      setChart(data)
      setChartError(null)
      setUpdatedAt(new Date().toISOString())
    } catch (error) {
      if (mine !== requestId.current) return
      handleError(error, setChartError)
    }
  }, [api, device, characteristic, handleError])

  useEffect(() => {
    setChart(null)
    setChartError(null)
    const counter = requestId
    const first = setTimeout(() => void loadChart(), 0)
    const visible = () => typeof document === 'undefined' || document.visibilityState !== 'hidden'
    const timer = pollIntervalMs > 0 ? setInterval(() => {
      if (visible()) void loadChart()
    }, pollIntervalMs) : null
    const onVisibility = () => {
      if (pollIntervalMs > 0 && visible()) void loadChart()
    }
    if (pollIntervalMs > 0 && typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', onVisibility)
    }
    return () => {
      clearTimeout(first)
      if (timer !== null) clearInterval(timer)
      if (pollIntervalMs > 0 && typeof document !== 'undefined') {
        document.removeEventListener('visibilitychange', onVisibility)
      }
      counter.current++
    }
  }, [loadChart, pollIntervalMs, reloadKey])

  const refresh = () => {
    setReloadKey((k) => k + 1)
  }

  const selectedDevice = devices?.find((d) => d.device === device)
  const violations = chart ? chart.points.filter((p) => p.rules.length > 0).length : 0

  return (
    <section aria-labelledby={`${id}-title`} className="panel chart-section">
      <div className="chart-header">
        <h2 id={`${id}-title`}>Control chart</h2>
        {chart ? (
          <span className={`badge badge-${chart.status.replace(/[^a-z-]/g, '')}`} data-testid="chart-status">
            {STATUS_TEXT[chart.status] ?? chart.status}
          </span>
        ) : null}
      </div>

      <div className="filters" role="group" aria-label="Chart selection">
        <div className="field">
          <label htmlFor={`${id}-device`}>Device</label>
          <select
            id={`${id}-device`}
            value={device}
            onChange={(e) => setDevice(e.target.value)}
            disabled={!devices || devices.length === 0}
          >
            {devices?.map((d) => (
              <option key={d.device} value={d.device}>{d.device}</option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={`${id}-characteristic`}>Characteristic</label>
          <select
            id={`${id}-characteristic`}
            value={characteristic}
            onChange={(e) => setCharacteristic(e.target.value)}
            disabled={characteristics.length === 0}
          >
            {characteristics.map((c) => (
              <option key={c} value={c}>{c}</option>
            ))}
          </select>
        </div>
        <div className="actions">
          <button type="button" onClick={refresh}>Refresh</button>
        </div>
      </div>

      {devicesError ? <p role="alert" className="error">{devicesError}</p> : null}
      {chartError ? <p role="alert" className="error">{chartError}</p> : null}

      {devices === null && !devicesError ? <p role="status" className="note">Loading devices…</p> : null}
      {devices !== null && devices.length === 0 ? (
        <p role="status" className="note">No devices have reported data yet.</p>
      ) : null}
      {devices !== null && devices.length > 0 && !characteristic ? (
        <p role="status" className="note">This device has no characteristics yet.</p>
      ) : null}
      {device && characteristic && chart === null && !chartError ? (
        <p role="status" className="note">Loading chart…</p>
      ) : null}
      {chart !== null && chart.points.length === 0 ? (
        <p role="status" className="note">No measurements recorded yet for {chart.device} {chart.characteristic}.</p>
      ) : null}

      {chart !== null && chart.points.length > 0 ? (
        <>
          <div className="chart-scroll" role="region" aria-label="Control chart" tabIndex={0}>
            <ControlChart chart={chart} />
          </div>
          <ul className="chart-legend" aria-label="Chart legend">
            <li><span className="key key-series" /> Measurement</li>
            <li><span className="key key-violation" /> Rule violation (point to a marker for the rules)</li>
            <li><span className="key key-center" /> Center line (CL)</li>
            <li><span className="key key-limit" /> Control limits (UCL, LCL)</li>
            <li><span className="key key-sigma" /> ±1σ and ±2σ</li>
          </ul>
          <dl className="chart-stats">
            <div><dt>Device</dt><dd>{chart.device}{selectedDevice ? ` (${selectedDevice.state})` : ''}</dd></div>
            <div><dt>Characteristic</dt><dd>{chart.characteristic}</dd></div>
            <div><dt>Points shown</dt><dd>{chart.points.length}</dd></div>
            <div><dt>Points with rule hits</dt><dd>{violations}</dd></div>
            {chart.limits ? (
              <>
                <div><dt>Limits</dt><dd>{chart.limits.source}{chart.limits.baselineSize ? ` (baseline ${chart.limits.baselineSize})` : ''}</dd></div>
                <div><dt>Sigma (within)</dt><dd>{chart.limits.sigma.toFixed(4)}</dd></div>
              </>
            ) : (
              <div><dt>Limits</dt><dd>Not established yet</dd></div>
            )}
          </dl>
          {chart.status === 'baseline-pending' ? (
            <p className="note">The baseline is not complete yet, so limits may be provisional or missing.</p>
          ) : null}
          <p className="note chart-rules">
            Western Electric rules: {Object.values(RULE_LABELS).join(' · ')}.{' '}
            {pollIntervalMs > 0 ? ` Refreshes every ${Math.round(pollIntervalMs / 1000)} s` : ''}
            {updatedAt ? `; last updated ${formatUtc(updatedAt)}` : ''}.
          </p>
        </>
      ) : null}
    </section>
  )
}
