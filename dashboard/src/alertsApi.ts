/** Client for the alerts endpoints (`GET /api/v1/alerts`, `POST /api/v1/alerts/{id}/acknowledge`). Same-origin only. */

export type AlertState = 'Open' | 'Acknowledged'

export type Alert = {
  id: number
  violationId: number
  device: string
  characteristic: string
  rule: number
  ruleName: string
  severity: string
  value: number
  raisedAt: string
  state: AlertState
  acknowledgedBy: string | null
  acknowledgedAt: string | null
  note: string | null
}

export type AlertQuery = {
  /** Omit for both states. */
  state?: AlertState
  device?: string
  /** ISO 8601, inclusive. */
  from?: string
  /** ISO 8601, exclusive. */
  to?: string
  limit?: number
}

export type ApiErrorKind =
  | 'unauthorized'
  | 'forbidden'
  | 'validation'
  | 'notFound'
  | 'conflict'
  | 'rateLimited'
  | 'server'
  | 'network'
  | 'invalid'

export class ApiError extends Error {
  kind: ApiErrorKind
  status: number
  /** Problem-details `detail` or `title` from the server, shown only as text. */
  detail: string | null
  /** Problem-details validation `errors`, keyed by parameter. */
  errors: Record<string, string[]>
  retryAfterSeconds: number | null
  constructor(
    kind: ApiErrorKind,
    status: number,
    message: string,
    extra: { detail?: string | null; errors?: Record<string, string[]>; retryAfterSeconds?: number | null } = {},
  ) {
    super(message)
    this.name = 'ApiError'
    this.kind = kind
    this.status = status
    this.detail = extra.detail ?? null
    this.errors = extra.errors ?? {}
    this.retryAfterSeconds = extra.retryAfterSeconds ?? null
  }
}

export type ApiFetch = (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>

export const ALERT_LIMIT_DEFAULT = 100
export const ALERT_LIMIT_MAX = 1000
/** Same rule as the API for device names in query strings. */
export const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function nullableString(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function malformed(): ApiError {
  return new ApiError('invalid', 200, 'The server sent an unexpected alert response.')
}

export function parseAlert(value: unknown): Alert {
  if (!isRecord(value)) {
    throw malformed()
  }
  const { id, violationId, device, characteristic, rule, ruleName, severity, raisedAt, state } = value
  const alertValue = value.value
  if (
    typeof id !== 'number' || !Number.isSafeInteger(id) ||
    typeof violationId !== 'number' ||
    typeof device !== 'string' ||
    typeof characteristic !== 'string' ||
    typeof rule !== 'number' ||
    typeof ruleName !== 'string' ||
    typeof severity !== 'string' ||
    typeof alertValue !== 'number' ||
    typeof raisedAt !== 'string' ||
    (state !== 'Open' && state !== 'Acknowledged')
  ) {
    throw malformed()
  }
  return {
    id,
    violationId,
    device,
    characteristic,
    rule,
    ruleName,
    severity,
    value: alertValue,
    raisedAt,
    state,
    acknowledgedBy: nullableString(value.acknowledgedBy),
    acknowledgedAt: nullableString(value.acknowledgedAt),
    note: nullableString(value.note),
  }
}

function parseRetryAfter(response: Response): number | null {
  const raw = response.headers.get('Retry-After')
  if (raw === null || !/^\d{1,6}$/.test(raw.trim())) {
    return null
  }
  return Number.parseInt(raw.trim(), 10)
}

async function toApiError(response: Response): Promise<ApiError> {
  let detail: string | null = null
  let errors: Record<string, string[]> = {}
  try {
    const body: unknown = await response.json()
    if (isRecord(body)) {
      detail = nullableString(body.detail) ?? nullableString(body.title)
      if (isRecord(body.errors)) {
        errors = {}
        for (const [key, messages] of Object.entries(body.errors)) {
          if (Array.isArray(messages)) {
            errors[key] = messages.filter((m): m is string => typeof m === 'string')
          }
        }
      }
    }
  } catch {
    // Not JSON (for example an HTML error page from a proxy): the status alone decides.
  }
  const status = response.status
  const extra = { detail, errors }
  switch (status) {
    case 401:
      return new ApiError('unauthorized', status, 'You are not signed in or your session has expired.', extra)
    case 403:
      return new ApiError('forbidden', status, 'The server refused this request.', extra)
    case 400:
      return new ApiError('validation', status, 'The server rejected the request.', extra)
    case 404:
      return new ApiError('notFound', status, 'The alert no longer exists.', extra)
    case 409:
      return new ApiError('conflict', status, 'The alert was updated by another request.', extra)
    case 429:
      return new ApiError('rateLimited', status, 'Too many requests.', { ...extra, retryAfterSeconds: parseRetryAfter(response) })
    case 502:
    case 503:
    case 504:
      // nginx (or another proxy) is up but the API is not: same user-facing case as a network failure.
      return new ApiError('network', status, 'The server could not be reached.', extra)
    default:
      return new ApiError('server', status, `The server returned an error (${status}).`, extra)
  }
}

async function send(apiFetch: ApiFetch, url: string, init: RequestInit): Promise<Response> {
  let response: Response
  try {
    response = await apiFetch(url, init)
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') {
      throw error
    }
    throw new ApiError('network', 0, 'The server could not be reached.')
  }
  if (!response.ok) {
    throw await toApiError(response)
  }
  return response
}

export function buildAlertsUrl(query: AlertQuery = {}): string {
  const params = new URLSearchParams()
  if (query.state) {
    params.set('state', query.state)
  }
  if (query.device) {
    params.set('device', query.device)
  }
  if (query.from) {
    params.set('from', query.from)
  }
  if (query.to) {
    params.set('to', query.to)
  }
  if (query.limit !== undefined) {
    params.set('limit', String(query.limit))
  }
  const qs = params.toString()
  return qs ? `/api/v1/alerts?${qs}` : '/api/v1/alerts'
}

export type AlertsApi = {
  list(query?: AlertQuery, signal?: AbortSignal): Promise<Alert[]>
  /** `note` must already be validated (see `validateNote`). The body never carries an acknowledger. */
  acknowledge(id: number, note: string | null): Promise<Alert>
}

/**
 * `apiFetch` should be the session client's `apiFetch` (`createAuthClient().apiFetch`): it adds the `X-CSRF-Token`
 * header to state-changing requests and sends the HttpOnly session cookie. No credential is handled here.
 */
export function createAlertsApi(apiFetch: ApiFetch): AlertsApi {
  return {
    async list(query = {}, signal) {
      const response = await send(apiFetch, buildAlertsUrl(query), { headers: { Accept: 'application/json' }, signal })
      let body: unknown
      try {
        body = await response.json()
      } catch {
        throw malformed()
      }
      if (!Array.isArray(body)) {
        throw malformed()
      }
      return body.map(parseAlert)
    },
    async acknowledge(id, note) {
      if (!Number.isSafeInteger(id) || id <= 0) {
        throw new ApiError('notFound', 404, 'The alert no longer exists.')
      }
      const response = await send(apiFetch, `/api/v1/alerts/${id}/acknowledge`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify(note === null ? {} : { note }),
      })
      let body: unknown
      try {
        body = await response.json()
      } catch {
        throw malformed()
      }
      return parseAlert(body)
    },
  }
}
