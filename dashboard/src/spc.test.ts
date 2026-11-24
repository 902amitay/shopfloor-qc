import { describe, expect, it } from 'vitest'
import { capability, capabilityStatus, mean, sampleStdDev, tryCapability } from './spc'

describe('spc helpers', () => {
  const data = [2, 4, 4, 4, 5, 5, 7, 9]

  it('computes mean and sample standard deviation', () => {
    expect(mean(data)).toBe(5)
    expect(sampleStdDev(data)).toBeCloseTo(Math.sqrt(32 / 7), 10)
  })

  it('computes Cp and Cpk', () => {
    const s = Math.sqrt(32 / 7)
    const result = capability(data, 0, 12)
    expect(result.cp).toBeCloseTo(12 / (6 * s), 10)
    expect(result.cpk).toBeCloseTo(5 / (3 * s), 10)
  })

  it('classifies capability with standard thresholds', () => {
    expect(capabilityStatus(1.5)).toBe('capable')
    expect(capabilityStatus(1.33)).toBe('capable')
    expect(capabilityStatus(1.1)).toBe('marginal')
    expect(capabilityStatus(0.8)).toBe('incapable')
  })

  it('rejects invalid input', () => {
    expect(() => mean([])).toThrow()
    expect(() => capability(data, 5, 5)).toThrow()
  })

  it('tryCapability returns null for zero variation or too few samples instead of throwing', () => {
    expect(tryCapability([25, 25, 25, 25], 24, 26)).toBeNull()
    expect(tryCapability([25], 24, 26)).toBeNull()
    expect(tryCapability(data, 5, 5)).toBeNull()
    expect(tryCapability(data, 0, 12)).toEqual(capability(data, 0, 12))
  })
})
