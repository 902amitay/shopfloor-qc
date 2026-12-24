import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { ApiError } from './alertsApi'
import { formatUtc } from './alertsView'
import type { CapabilityApi, CapabilityRow } from './capabilityApi'

type CapabilityPanelProps = {
  api: CapabilityApi
  onUnauthorized: () => void
  /** Refresh interval in ms. 0 turns periodic refresh off. */
  pollIntervalMs?: number
}

function describe(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.kind === 'network') return 'The server could not be reached. Check the connection and try again.'
    if (error.kind === 'forbidden') return 'The server refused this request. Your role may not allow reading capability data.'
    return error.message
  }
  return 'Could not load the capability table.'
}

const fmt = (v: number | null, digits = 2) => (v === null ? 'n/a' : v.toFixed(digits))

export default function CapabilityPanel({ api, onUnauthorized, pollIntervalMs = 30_000 }: CapabilityPanelProps) {
  const id = useId()
  const [rows, setRows] = useState<CapabilityRow[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [updatedAt, setUpdatedAt] = useState<string | null>(null)
  const requestId = useRef(0)
  const onUnauthorizedRef = useRef(onUnauthorized)
  useEffect(() => {
    onUnauthorizedRef.current = onUnauthorized
  }, [onUnauthorized])

  const load = useCallback(async () => {
    const mine = ++requestId.current
    try {
      const list = await api.list()
      if (mine !== requestId.current) return
      setRows(list)
      setError(null)
      setUpdatedAt(new Date().toISOString())
    } catch (e) {
      if (mine !== requestId.current) return
      if (e instanceof ApiError && e.kind === 'unauthorized') {
        onUnauthorizedRef.current()
        return
      }
      setError(describe(e))
    }
  }, [api])

  useEffect(() => {
    const counter = requestId
    const first = setTimeout(() => void load(), 0)
    const visible = () => typeof document === 'undefined' || document.visibilityState !== 'hidden'
    const timer = pollIntervalMs > 0 ? setInterval(() => {
      if (visible()) void load()
    }, pollIntervalMs) : null
    return () => {
      clearTimeout(first)
      if (timer !== null) clearInterval(timer)
      counter.current++
    }
  }, [load, pollIntervalMs])

  return (
    <section aria-labelledby={`${id}-title`} className="panel capability-section">
      <h2 id={`${id}-title`}>Process capability</h2>
      {error ? <p role="alert" className="error">{error}</p> : null}
      {rows === null && !error ? <p role="status" className="note">Loading capability…</p> : null}
      {rows !== null && rows.length === 0 ? (
        <p role="status" className="note">
          No specification limits are configured, so Cp and Cpk cannot be computed. Add LSL and USL per characteristic in the
          API configuration (section <code>Capability:Specifications</code>).
        </p>
      ) : null}
      {rows !== null && rows.length > 0 ? (
        <>
          <div className="table-scroll" role="region" aria-label="Capability table" tabIndex={0}>
            <table className="capability">
              <caption className="visually-hidden">Cp and Cpk per characteristic from live measurements</caption>
              <thead>
                <tr>
                  <th scope="col">Device</th>
                  <th scope="col">Characteristic</th>
                  <th scope="col">LSL</th>
                  <th scope="col">USL</th>
                  <th scope="col">Samples</th>
                  <th scope="col">Mean</th>
                  <th scope="col">Sigma</th>
                  <th scope="col">Cp</th>
                  <th scope="col">Cpk</th>
                  <th scope="col">Status</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={`${r.device}/${r.characteristic}`} data-testid={`capability-${r.device}-${r.characteristic}`}>
                    <td>{r.device}</td>
                    <td>{r.characteristic}</td>
                    <td>{r.lsl}</td>
                    <td>{r.usl}</td>
                    <td>{r.sampleCount}</td>
                    <td>{fmt(r.mean, 3)}</td>
                    <td>{fmt(r.sigma, 4)}</td>
                    <td>{fmt(r.cp)}</td>
                    <td>{fmt(r.cpk)}</td>
                    <td className={`status-${r.status}`}>{r.status.replace('-', ' ')}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="note">
            Computed by the API from the most recent stored measurements of each characteristic, using the sample mean and
            sample standard deviation and the configured specification limits. Status: capable (Cpk ≥ 1.33), marginal (1.00–1.33),
            incapable (Cpk &lt; 1.00).
            {pollIntervalMs > 0 ? ` Refreshes every ${Math.round(pollIntervalMs / 1000)} s` : ''}
            {updatedAt ? `; last updated ${formatUtc(updatedAt)}` : ''}.
          </p>
        </>
      ) : null}
    </section>
  )
}
