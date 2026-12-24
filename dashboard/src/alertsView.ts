import { ApiError } from './alertsApi'
import { SessionError } from './auth'

/** Roles that may acknowledge. The server enforces this too; the UI only hides what would be refused. */
export function canAcknowledge(role: string | null): boolean {
  return role === 'QualityEngineer' || role === 'Admin'
}

export function formatUtc(iso: string | null): string {
  if (!iso) {
    return ''
  }
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) {
    return iso
  }
  return `${date.toISOString().slice(0, 19).replace('T', ' ')} UTC`
}

export function describeError(error: unknown, action: 'load' | 'acknowledge'): string {
  if (!(error instanceof ApiError)) {
    return `Could not ${action} alerts.`
  }
  switch (error.kind) {
    case 'unauthorized':
      return 'Your session has expired. Sign in again.'
    case 'forbidden':
      return action === 'acknowledge'
        ? 'The server refused this action. Your role may not allow acknowledging alerts, or the request failed the CSRF check. Reload the page and sign in again if this continues.'
        : 'The server refused this request. Your role may not allow reading alerts.'
    case 'validation': {
      const messages = Object.values(error.errors).flat()
      return messages.length > 0 ? messages.join(' ') : (error.detail ?? error.message)
    }
    case 'notFound':
      return 'This alert no longer exists. The list has been refreshed.'
    case 'conflict':
      return 'Another request updated this alert at the same time. Try again.'
    case 'rateLimited':
      return error.retryAfterSeconds !== null
        ? `Too many requests. Try again in ${error.retryAfterSeconds} second${error.retryAfterSeconds === 1 ? '' : 's'}.`
        : 'Too many requests. Try again shortly.'
    case 'network':
      return 'The server could not be reached. Check the connection and try again.'
    default:
      return error.message
  }
}

export function describeSignInFailure(error: unknown): string {
  if (error instanceof SessionError) {
    switch (error.status) {
      case 401:
        return 'The token was rejected. It may be expired, for the wrong audience, or missing its subject or issuer.'
      case 403:
        return 'Sign-in was refused for this page origin.'
      case 404:
        return 'Token sign-in is not enabled on this server.'
      case 429:
        return 'Too many sign-in attempts. Wait a minute and try again.'
      default:
        return `Sign-in failed (${error.status}).`
    }
  }
  return 'The server could not be reached.'
}

/**
 * Display value for the alerts table: at most 4 decimal places, without trailing zeros, so floating-point
 * noise such as 25.060000000000002 does not widen the column. The stored value is unchanged.
 */
export function formatValue(value: number): string {
  if (!Number.isFinite(value)) {
    return String(value)
  }
  return String(Number(value.toFixed(4)))
}
