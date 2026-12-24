/** Client for the device, characteristic and individuals-chart endpoints. Same-origin only. */
import { ApiError, NAME_PATTERN, type ApiFetch } from './alertsApi'

export type Device = {
  device: string
  state: string
  characteristics: string[]
}

export type ChartLimits = {
  source: string
  center: number
  sigma: number
  ucl: number
  lcl: number
  mrUcl: number
  baselineSize: number
  establishedAt: string | null
}

export type ChartPoint = {
  timestamp: string
  value: number
  movingRange: number | null
  rules: number[]
}

export type ChartStatus = 'in-control' | 'out-of-control' | 'baseline-pending'

export type ChartData = {
  device: string
  characteristic: string
  status: string
  limits: ChartLimits | null
  points: ChartPoint[]
}

export const CHART_POINT_LIMIT = 100

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function malformed(): ApiError {
  return new ApiError('invalid', 200, 'The server sent an unexpected chart response.')
}

const finite = (v: unknown): v is number => typeof v === 'number' && Number.isFinite(v)

export function parseDevices(body: unknown): Device[] {
  if (!Array.isArray(body)) {
    throw malformed()
  }
  return body.map((d) => {
    if (!isRecord(d) || typeof d.device !== 'string' || !Array.isArray(d.characteristics)) {
      throw malformed()
    }
    return {
      device: d.device,
      state: typeof d.state === 'string' ? d.state : 'Unknown',
      characteristics: d.characteristics.filter((c): c is string => typeof c === 'string'),
    }
  })
}

export function parseChart(body: unknown): ChartData {
  if (!isRecord(body) || typeof body.device !== 'string' || typeof body.characteristic !== 'string' || !Array.isArray(body.points)) {
    throw malformed()
  }
  let limits: ChartLimits | null = null
  if (body.limits !== null && body.limits !== undefined) {
    const l = body.limits
    if (!isRecord(l) || !finite(l.center) || !finite(l.sigma) || !finite(l.ucl) || !finite(l.lcl) || !finite(l.mrUcl)) {
      throw malformed()
    }
    limits = {
      source: typeof l.source === 'string' ? l.source : 'unknown',
      center: l.center,
      sigma: l.sigma,
      ucl: l.ucl,
      lcl: l.lcl,
      mrUcl: l.mrUcl,
      baselineSize: typeof l.baselineSize === 'number' ? l.baselineSize : 0,
      establishedAt: typeof l.establishedAt === 'string' ? l.establishedAt : null,
    }
  }
  const points = body.points.map((p): ChartPoint => {
    if (!isRecord(p) || typeof p.timestamp !== 'string' || !finite(p.value)) {
      throw malformed()
    }
    return {
      timestamp: p.timestamp,
      value: p.value,
      movingRange: finite(p.movingRange) ? p.movingRange : null,
      rules: Array.isArray(p.rules) ? p.rules.filter((r): r is number => typeof r === 'number') : [],
    }
  })
  return {
    device: body.device,
    characteristic: body.characteristic,
    status: typeof body.status === 'string' ? body.status : 'unknown',
    limits,
    points,
  }
}

async function getJson(apiFetch: ApiFetch, url: string, signal?: AbortSignal): Promise<unknown> {
  let response: Response
  try {
    response = await apiFetch(url, { headers: { Accept: 'application/json' }, signal })
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') {
      throw error
    }
    throw new ApiError('network', 0, 'The server could not be reached.')
  }
  if (!response.ok) {
    const status = response.status
    if (status === 401) throw new ApiError('unauthorized', status, 'You are not signed in or your session has expired.')
    if (status === 403) throw new ApiError('forbidden', status, 'The server refused this request.')
    if (status === 404) throw new ApiError('notFound', status, 'The device or characteristic was not found.')
    if (status === 429) throw new ApiError('rateLimited', status, 'Too many requests.')
    if (status >= 502 && status <= 504) throw new ApiError('network', status, 'The server could not be reached.')
    throw new ApiError('server', status, `The server returned an error (${status}).`)
  }
  try {
    return await response.json()
  } catch {
    throw malformed()
  }
}

export type ChartApi = {
  listDevices(signal?: AbortSignal): Promise<Device[]>
  getChart(device: string, characteristic: string, limit?: number, signal?: AbortSignal): Promise<ChartData>
}

export function chartUrl(device: string, characteristic: string, limit = CHART_POINT_LIMIT): string {
  return `/api/v1/devices/${encodeURIComponent(device)}/characteristics/${encodeURIComponent(characteristic)}/chart?limit=${limit}`
}

export function createChartApi(apiFetch: ApiFetch): ChartApi {
  return {
    async listDevices(signal) {
      return parseDevices(await getJson(apiFetch, '/api/v1/devices', signal))
    },
    async getChart(device, characteristic, limit = CHART_POINT_LIMIT, signal) {
      if (!NAME_PATTERN.test(device) || !NAME_PATTERN.test(characteristic)) {
        throw new ApiError('notFound', 404, 'The device or characteristic was not found.')
      }
      return parseChart(await getJson(apiFetch, chartUrl(device, characteristic, limit), signal))
    },
  }
}
