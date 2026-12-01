import { describe, expect, it } from 'vitest'
import { hasDisallowedCharacters, NOTE_MAX_LENGTH, validateNote } from './note'

describe('validateNote', () => {
  it('turns an empty or blank note into null', () => {
    expect(validateNote('')).toEqual({ ok: true, note: null })
    expect(validateNote('  \n\t ')).toEqual({ ok: true, note: null })
  })

  it('trims and keeps tab, CR and LF inside the note', () => {
    expect(validateNote('  line 1\r\n\tline 2  ')).toEqual({ ok: true, note: 'line 1\r\n\tline 2' })
  })

  it('accepts exactly 500 UTF-16 code units and rejects 501', () => {
    expect(validateNote('a'.repeat(NOTE_MAX_LENGTH))).toMatchObject({ ok: true })
    expect(validateNote('a'.repeat(NOTE_MAX_LENGTH + 1))).toMatchObject({ ok: false })
  })

  it('counts a surrogate pair as two units, like the API', () => {
    expect(validateNote('😀'.repeat(250))).toMatchObject({ ok: true })
    expect(validateNote('😀'.repeat(251))).toMatchObject({ ok: false })
  })

  it('measures the length after trimming, like the API', () => {
    expect(validateNote(`${' '.repeat(10)}${'a'.repeat(500)}${' '.repeat(10)}`)).toMatchObject({ ok: true })
  })

  it('rejects control characters other than tab, CR and LF', () => {
    for (const c of ['\u0000', '\u0007', '\u001b', '\u007f', '\u0085', '\u009f']) {
      expect(validateNote(`a${c}b`)).toMatchObject({ ok: false })
    }
  })

  it('rejects bidirectional override characters and keeps other Unicode', () => {
    for (const c of ['\u202a', '\u202b', '\u202c', '\u202d', '\u202e', '\u2066', '\u2067', '\u2068', '\u2069']) {
      expect(hasDisallowedCharacters(`x${c}y`)).toBe(true)
    }
    expect(validateNote('Größe prüfen – 検査 ✓')).toMatchObject({ ok: true })
    expect(hasDisallowedCharacters('\u200f')).toBe(false)
  })

  it('checks the characters of the raw text even where trimming would remove them', () => {
    expect(validateNote('\u0007')).toMatchObject({ ok: false })
  })
})
