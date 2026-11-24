// Client-side SPC helpers mirroring ShopFloorQc.Spc (the .NET library is the source of truth).

export function mean(values: readonly number[]): number {
  if (values.length === 0) throw new Error('At least one value is required.')
  return values.reduce((a, b) => a + b, 0) / values.length
}

export function sampleStdDev(values: readonly number[]): number {
  if (values.length < 2) throw new Error('At least two values are required.')
  const m = mean(values)
  const sumSq = values.reduce((acc, v) => acc + (v - m) ** 2, 0)
  return Math.sqrt(sumSq / (values.length - 1))
}

export interface Capability {
  cp: number
  cpk: number
}

export function capability(values: readonly number[], lsl: number, usl: number): Capability {
  if (!(usl > lsl)) throw new Error('USL must be greater than LSL.')
  const m = mean(values)
  const s = sampleStdDev(values)
  if (!(s > 0)) throw new Error('Sigma must be positive.')
  return { cp: (usl - lsl) / (6 * s), cpk: Math.min(usl - m, m - lsl) / (3 * s) }
}

export type CapabilityStatus = 'capable' | 'marginal' | 'incapable'

/** Common industry thresholds: Cpk >= 1.33 capable, 1.0..1.33 marginal, below 1.0 incapable. */
export function capabilityStatus(cpk: number): CapabilityStatus {
  if (cpk >= 1.33) return 'capable'
  if (cpk >= 1.0) return 'marginal'
  return 'incapable'
}

/**
 * Like {@link capability} but returns null instead of throwing when Cp/Cpk is undefined:
 * fewer than two samples, or zero variation (sigma = 0), e.g. a stuck sensor.
 */
export function tryCapability(values: readonly number[], lsl: number, usl: number): Capability | null {
  if (values.length < 2 || !(usl > lsl)) return null
  const s = sampleStdDev(values)
  if (!(s > 0) || !Number.isFinite(s)) return null
  return capability(values, lsl, usl)
}
