/** Client for `GET /api/v1/capability`: live Cp/Cpk for characteristics with configured specification limits. */
import { ApiError, type ApiFetch } from './alertsApi'

export type CapabilityStatus = 'capable' | 'marginal' | 'incapable' | 'insufficient-data'

export type CapabilityRow = {
  device: string
  characteristic: string
  lsl: number
  usl: number
  sampleCount: number
  mean: number | null
  sigma: number | null
  cp: number | null
  cpk: number | null
  status: CapabilityStatus
}

const STATUSES: readonly string[] = ['capable', 'marginal', 'incapable', 'insufficient-data']

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

const finite = (v: unknown): v is number => typeof v === 'number' && Number.isFinite(v)
const finiteOrNull = (v: unknown): v is number | null => v === null || finite(v)

function malformed(): ApiError {
  return new ApiError('invalid', 200, 'The server sent an unexpected capability response.')
}

export function parseCapability(body: unknown): CapabilityRow[] {
  if (!Array.isArray(body)) {
    throw malformed()
  }
  return body.map((r): CapabilityRow => {
    if (
      !isRecord(r) ||
      typeof r.device !== 'string' ||
      typeof r.characteristic !== 'string' ||
      !finite(r.lsl) ||
      !finite(r.usl) ||
      typeof r.sampleCount !== 'number' ||
      !finiteOrNull(r.mean) ||
      !finiteOrNull(r.sigma) ||
      !finiteOrNull(r.cp) ||
      !finiteOrNull(r.cpk) ||
      typeof r.status !== 'string' ||
      !STATUSES.includes(r.status)
    ) {
      throw malformed()
    }
    return {
      device: r.device,
      characteristic: r.characteristic,
      lsl: r.lsl,
      usl: r.usl,
      sampleCount: r.sampleCount,
      mean: r.mean,
      sigma: r.sigma,
      cp: r.cp,
      cpk: r.cpk,
      status: r.status as CapabilityStatus,
    }
  })
}

export type CapabilityApi = {
  list(signal?: AbortSignal): Promise<CapabilityRow[]>
}

export function createCapabilityApi(apiFetch: ApiFetch): CapabilityApi {
  return {
    async list(signal) {
      let response: Response
      try {
        response = await apiFetch('/api/v1/capability', { headers: { Accept: 'application/json' }, signal })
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
        if (status === 429) throw new ApiError('rateLimited', status, 'Too many requests.')
        if (status >= 502 && status <= 504) throw new ApiError('network', status, 'The server could not be reached.')
        throw new ApiError('server', status, `The server returned an error (${status}).`)
      }
      try {
        return parseCapability(await response.json())
      } catch (error) {
        if (error instanceof ApiError) throw error
        throw malformed()
      }
    },
  }
}
