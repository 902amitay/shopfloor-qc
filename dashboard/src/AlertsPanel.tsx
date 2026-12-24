import { useCallback, useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent, type ReactNode } from 'react'
import {
  ALERT_LIMIT_DEFAULT,
  ALERT_LIMIT_MAX,
  ApiError,
  NAME_PATTERN,
  type Alert,
  type AlertQuery,
  type AlertsApi,
  type AlertState,
} from './alertsApi'
import { NOTE_MAX_LENGTH, validateNote } from './note'
import { ruleLabel } from './ruleNames'
import { canAcknowledge, describeError, formatUtc, formatValue } from './alertsView'

type Filters = { state: AlertState | 'All'; device: string; from: string; to: string; limit: string }

const DEFAULT_FILTERS: Filters = { state: 'Open', device: '', from: '', to: '', limit: String(ALERT_LIMIT_DEFAULT) }

/** `datetime-local` has no zone; the panel documents and labels it as UTC. */
function toIso(value: string): string | null {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2})?$/.test(value)) {
    return null
  }
  const date = new Date(`${value}${value.length === 16 ? ':00' : ''}Z`)
  return Number.isNaN(date.getTime()) ? null : date.toISOString()
}

function buildQuery(filters: Filters): { query: AlertQuery } | { errors: Record<string, string> } {
  const errors: Record<string, string> = {}
  const query: AlertQuery = {}
  if (filters.state !== 'All') {
    query.state = filters.state
  }
  const device = filters.device.trim()
  if (device) {
    if (NAME_PATTERN.test(device)) {
      query.device = device
    } else {
      errors.device = 'Use letters, digits, dot, underscore or hyphen (at most 100 characters, starting with a letter or digit).'
    }
  }
  for (const key of ['from', 'to'] as const) {
    if (filters[key]) {
      const iso = toIso(filters[key])
      if (iso) {
        query[key] = iso
      } else {
        errors[key] = 'Enter a valid date and time.'
      }
    }
  }
  if (query.from && query.to && query.from >= query.to) {
    errors.to = 'The end must be later than the start.'
  }
  const limit = Number(filters.limit)
  if (!/^\d{1,4}$/.test(filters.limit.trim()) || limit < 1 || limit > ALERT_LIMIT_MAX) {
    errors.limit = `Enter a whole number from 1 to ${ALERT_LIMIT_MAX}.`
  } else {
    query.limit = limit
  }
  return Object.keys(errors).length > 0 ? { errors } : { query }
}

type AlertsPanelProps = {
  api: AlertsApi
  /** The server-reported role. The panel never decodes a token. */
  role: string | null
  /** Called when the API answers 401 so the page can show the sign-in form. */
  onUnauthorized: () => void
  /** Refresh interval in ms until a push channel exists (#12). 0 turns polling off. */
  pollIntervalMs?: number
}

export default function AlertsPanel({ api, role, onUnauthorized, pollIntervalMs = 30_000 }: AlertsPanelProps) {
  const id = useId()
  const [draft, setDraft] = useState<Filters>(DEFAULT_FILTERS)
  const [filterErrors, setFilterErrors] = useState<Record<string, string>>({})
  const [applied, setApplied] = useState<AlertQuery>({ state: 'Open', limit: ALERT_LIMIT_DEFAULT })
  const [alerts, setAlerts] = useState<Alert[] | null>(null)
  const [loading, setLoading] = useState(false)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [updatedAt, setUpdatedAt] = useState<string | null>(null)

  const [target, setTarget] = useState<Alert | null>(null)
  const [noteText, setNoteText] = useState('')
  const [noteError, setNoteError] = useState<string | null>(null)
  const [ackBusy, setAckBusy] = useState(false)
  const [ackError, setAckError] = useState<string | null>(null)
  const [result, setResult] = useState<string | null>(null)

  const requestId = useRef(0)
  const noteRef = useRef<HTMLTextAreaElement | null>(null)
  const statusRef = useRef<HTMLDivElement | null>(null)
  const returnFocus = useRef<HTMLElement | null>(null)
  const onUnauthorizedRef = useRef(onUnauthorized)
  useEffect(() => {
    onUnauthorizedRef.current = onUnauthorized
  }, [onUnauthorized])

  const mayAcknowledge = canAcknowledge(role)

  const load = useCallback(async () => {
    const mine = ++requestId.current
    try {
      const list = await api.list(applied)
      if (mine !== requestId.current) {
        return
      }
      setAlerts(list)
      setTarget((current) => (current && list.some((a) => a.id === current.id) ? current : null))
      setLoadError(null)
      setUpdatedAt(new Date().toISOString())
    } catch (error) {
      if (mine !== requestId.current) {
        return
      }
      if (error instanceof ApiError && error.kind === 'unauthorized') {
        onUnauthorizedRef.current()
        return
      }
      setLoadError(describeError(error, 'load'))
    } finally {
      if (mine === requestId.current) {
        setLoading(false)
      }
    }
  }, [api, applied])

  useEffect(() => {
    const counter = requestId
    // Deferred by a tick so a StrictMode remount does not send the first request twice.
    const first = setTimeout(() => void load(), 0)
    const visible = () => typeof document === 'undefined' || document.visibilityState !== 'hidden'
    const timer = pollIntervalMs > 0 ? setInterval(() => {
      if (visible()) {
        void load()
      }
    }, pollIntervalMs) : null
    const onVisibility = () => {
      if (pollIntervalMs > 0 && visible()) {
        void load()
      }
    }
    if (pollIntervalMs > 0 && typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', onVisibility)
    }
    return () => {
      clearTimeout(first)
      if (timer !== null) {
        clearInterval(timer)
      }
      if (pollIntervalMs > 0 && typeof document !== 'undefined') {
        document.removeEventListener('visibilitychange', onVisibility)
      }
      counter.current++
    }
  }, [load, pollIntervalMs])

  useEffect(() => {
    if (target) {
      noteRef.current?.focus()
    }
  }, [target])

  function applyFilters(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const built = buildQuery(draft)
    if ('errors' in built) {
      setFilterErrors(built.errors)
      return
    }
    setFilterErrors({})
    setLoading(true)
    setApplied(built.query)
  }

  function refresh() {
    setLoading(true)
    void load()
  }

  function resetFilters() {
    setDraft(DEFAULT_FILTERS)
    setFilterErrors({})
    setLoading(true)
    setApplied({ state: 'Open', limit: ALERT_LIMIT_DEFAULT })
  }

  function openAcknowledge(alert: Alert, trigger: HTMLElement) {
    returnFocus.current = trigger
    setTarget(alert)
    setNoteText('')
    setNoteError(null)
    setAckError(null)
    setResult(null)
  }

  function closeAcknowledge() {
    setTarget(null)
    setAckError(null)
    setNoteError(null)
    const trigger = returnFocus.current
    returnFocus.current = null
    // Wait for the row to re-render before moving focus back.
    setTimeout(() => {
      if (trigger?.isConnected) {
        trigger.focus()
      } else {
        // The acknowledged row no longer offers the button: announce the result where it is shown.
        statusRef.current?.focus()
      }
    }, 0)
  }

  async function submitAcknowledge(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!target || ackBusy) {
      return
    }
    const checked = validateNote(noteText)
    if (!checked.ok) {
      setNoteError(checked.message)
      return
    }
    setNoteError(null)
    setAckError(null)
    setAckBusy(true)
    try {
      const updated = await api.acknowledge(target.id, checked.note)
      setAlerts((current) => current?.map((a) => (a.id === updated.id ? updated : a)) ?? current)
      const kept = checked.note !== null && updated.note !== checked.note
      setResult(
        `Alert ${updated.id} is acknowledged by ${updated.acknowledgedBy ?? 'unknown'} at ${formatUtc(updated.acknowledgedAt)}.` +
          (kept ? ' It was already acknowledged, so the original acknowledger, time and note were kept and your note was not saved.' : ''),
      )
      closeAcknowledge()
    } catch (error) {
      if (error instanceof ApiError && error.kind === 'unauthorized') {
        onUnauthorizedRef.current()
        return
      }
      if (error instanceof ApiError && error.kind === 'validation' && error.errors.note?.length) {
        setNoteError(error.errors.note.join(' '))
      } else {
        setAckError(describeError(error, 'acknowledge'))
      }
      if (error instanceof ApiError && error.kind === 'notFound') {
        void load()
      }
    } finally {
      setAckBusy(false)
    }
  }

  function onFormKeyDown(event: KeyboardEvent<HTMLFormElement>) {
    if (event.key === 'Escape' && !ackBusy) {
      event.stopPropagation()
      closeAcknowledge()
    }
  }

  const trimmedLength = noteText.trim().length
  const shown = alerts ?? []
  const limitReached = alerts !== null && applied.limit !== undefined && alerts.length >= applied.limit
  const columns = mayAcknowledge ? 9 : 8

  return (
    <section aria-labelledby={`${id}-title`} className="panel">
      <h2 id={`${id}-title`}>Alerts</h2>

      <form className="filters" onSubmit={applyFilters} aria-label="Alert filters" noValidate>
        <div className="field">
          <label htmlFor={`${id}-state`}>State</label>
          <select
            id={`${id}-state`}
            value={draft.state}
            onChange={(e) => setDraft({ ...draft, state: e.target.value as Filters['state'] })}
          >
            <option value="Open">Open</option>
            <option value="Acknowledged">Acknowledged</option>
            <option value="All">All</option>
          </select>
        </div>
        <div className="field">
          <label htmlFor={`${id}-device`}>Device</label>
          <input
            id={`${id}-device`}
            value={draft.device}
            onChange={(e) => setDraft({ ...draft, device: e.target.value })}
            aria-invalid={filterErrors.device ? true : undefined}
            aria-describedby={filterErrors.device ? `${id}-device-error` : undefined}
            autoComplete="off"
          />
          {filterErrors.device ? <p id={`${id}-device-error`} className="error">{filterErrors.device}</p> : null}
        </div>
        <div className="field">
          <label htmlFor={`${id}-from`}>From (UTC)</label>
          <input
            id={`${id}-from`}
            type="datetime-local"
            value={draft.from}
            onChange={(e) => setDraft({ ...draft, from: e.target.value })}
            aria-invalid={filterErrors.from ? true : undefined}
            aria-describedby={filterErrors.from ? `${id}-from-error` : undefined}
          />
          {filterErrors.from ? <p id={`${id}-from-error`} className="error">{filterErrors.from}</p> : null}
        </div>
        <div className="field">
          <label htmlFor={`${id}-to`}>To (UTC, exclusive)</label>
          <input
            id={`${id}-to`}
            type="datetime-local"
            value={draft.to}
            onChange={(e) => setDraft({ ...draft, to: e.target.value })}
            aria-invalid={filterErrors.to ? true : undefined}
            aria-describedby={filterErrors.to ? `${id}-to-error` : undefined}
          />
          {filterErrors.to ? <p id={`${id}-to-error`} className="error">{filterErrors.to}</p> : null}
        </div>
        <div className="field">
          <label htmlFor={`${id}-limit`}>Limit (1–{ALERT_LIMIT_MAX})</label>
          <input
            id={`${id}-limit`}
            inputMode="numeric"
            value={draft.limit}
            onChange={(e) => setDraft({ ...draft, limit: e.target.value })}
            aria-invalid={filterErrors.limit ? true : undefined}
            aria-describedby={filterErrors.limit ? `${id}-limit-error` : undefined}
          />
          {filterErrors.limit ? <p id={`${id}-limit-error`} className="error">{filterErrors.limit}</p> : null}
        </div>
        <div className="actions">
          <button type="submit">Apply filters</button>
          <button type="button" onClick={resetFilters}>Reset</button>
          <button type="button" onClick={refresh} disabled={loading}>Refresh</button>
        </div>
      </form>

      <div role="status" aria-live="polite" className="status" ref={statusRef} tabIndex={-1}>
        {result}
      </div>
      {loadError ? <p role="alert" className="error">{loadError}</p> : null}
      <p className="note">
        {alerts === null && loadError === null
          ? 'Loading alerts…'
          : alerts !== null
            ? `${shown.length} alert${shown.length === 1 ? '' : 's'}, newest first. ${pollIntervalMs > 0 ? `Refreshes every ${Math.round(pollIntervalMs / 1000)} s` : 'Automatic refresh is off'}${updatedAt ? `; last updated ${formatUtc(updatedAt)}` : ''}.`
            : ''}
        {limitReached ? ' The limit was reached, so older alerts are not shown. Narrow the date range or device, or raise the limit.' : ''}
      </p>

      <div className="table-scroll" role="region" aria-label="Alerts table" tabIndex={0}>
      <table className="alerts" aria-busy={loading}>
        <caption className="visually-hidden">Alerts raised from rule violations</caption>
        <thead>
          <tr>
            <th scope="col">Severity</th>
            <th scope="col">Rule</th>
            <th scope="col">Device</th>
            <th scope="col">Characteristic</th>
            <th scope="col">Value</th>
            <th scope="col">Raised</th>
            <th scope="col">State</th>
            <th scope="col">Acknowledgement</th>
            {mayAcknowledge ? <th scope="col">Action</th> : null}
          </tr>
        </thead>
        <tbody>
          {alerts !== null && shown.length === 0 ? (
            <tr>
              <td colSpan={columns}>No alerts match these filters.</td>
            </tr>
          ) : null}
          {shown.map((a) => (
            <AlertRows
              key={a.id}
              alert={a}
              columns={columns}
              mayAcknowledge={mayAcknowledge}
              active={target?.id === a.id}
              onAcknowledge={openAcknowledge}
              form={
                target?.id === a.id ? (
                  <form
                    aria-labelledby={`${id}-ack-title`}
                    onSubmit={(e) => void submitAcknowledge(e)}
                    onKeyDown={onFormKeyDown}
                    noValidate
                  >
                    <h3 id={`${id}-ack-title`}>Acknowledge alert {a.id}</h3>
                    <label htmlFor={`${id}-note`}>Note (optional)</label>
                    <textarea
                      id={`${id}-note`}
                      ref={noteRef}
                      rows={3}
                      value={noteText}
                      onChange={(e) => setNoteText(e.target.value)}
                      aria-describedby={`${id}-note-help${noteError ? ` ${id}-note-error` : ''}`}
                      aria-invalid={noteError ? true : undefined}
                      disabled={ackBusy}
                    />
                    <p id={`${id}-note-help`} className="note">
                      {trimmedLength} / {NOTE_MAX_LENGTH} characters. Plain text only. Your name comes from your sign-in, not from this form.
                    </p>
                    {noteError ? <p role="alert" id={`${id}-note-error`} className="error">{noteError}</p> : null}
                    {ackError ? <p role="alert" className="error">{ackError}</p> : null}
                    <div className="actions">
                      <button type="submit" disabled={ackBusy}>{ackBusy ? 'Acknowledging…' : 'Acknowledge'}</button>
                      <button type="button" onClick={closeAcknowledge} disabled={ackBusy}>Cancel</button>
                    </div>
                  </form>
                ) : null
              }
            />
          ))}
        </tbody>
      </table>
      </div>
    </section>
  )
}

type AlertRowsProps = {
  alert: Alert
  columns: number
  mayAcknowledge: boolean
  active: boolean
  onAcknowledge: (alert: Alert, trigger: HTMLElement) => void
  form: ReactNode
}

function AlertRows({ alert: a, columns, mayAcknowledge, active, onAcknowledge, form }: AlertRowsProps) {
  const open = a.state === 'Open'
  return (
    <>
      <tr data-testid={`alert-${a.id}`}>
        <td className={`severity-${a.severity.toLowerCase().replace(/[^a-z]/g, '')}`}>{a.severity}</td>
        <td className="col-rule" title={a.ruleName}>{ruleLabel(a.rule)}</td>
        <td className="col-nowrap">{a.device}</td>
        <td className="col-nowrap">{a.characteristic}</td>
        <td className="col-nowrap col-value" title={String(a.value)}>{formatValue(a.value)}</td>
        <td><time dateTime={a.raisedAt}>{formatUtc(a.raisedAt)}</time></td>
        <td className="col-nowrap">{a.state}</td>
        <td>
          {a.acknowledgedBy ? (
            <>
              <span>{a.acknowledgedBy}</span>
              {a.acknowledgedAt ? <> at <time dateTime={a.acknowledgedAt}>{formatUtc(a.acknowledgedAt)}</time></> : null}
              {a.note ? <span className="ack-note">{a.note}</span> : null}
            </>
          ) : (
            <span className="note">—</span>
          )}
        </td>
        {mayAcknowledge ? (
          <td className="col-action">
            {open ? (
              <button
                type="button"
                aria-label={`Acknowledge alert ${a.id}, rule ${a.rule} on ${a.device} ${a.characteristic}`}
                aria-expanded={active}
                onClick={(e) => onAcknowledge(a, e.currentTarget)}
              >
                Acknowledge
              </button>
            ) : null}
          </td>
        ) : null}
      </tr>
      {form ? (
        <tr>
          <td colSpan={columns} className="ack-form">{form}</td>
        </tr>
      ) : null}
    </>
  )
}
