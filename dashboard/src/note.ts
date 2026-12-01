/** Acknowledgement note rules. These mirror the API (`AlertFieldLimits.NormalizeNote`), which stays the authority. */

/** Maximum note length in UTF-16 code units (the same measure as JavaScript `string.length` and .NET `string.Length`). */
export const NOTE_MAX_LENGTH = 500

/** True for a control character other than tab, CR or LF, DEL, a C1 control, or a bidirectional override. */
export function hasDisallowedCharacters(value: string): boolean {
  for (let i = 0; i < value.length; i++) {
    const c = value.charCodeAt(i)
    if (c === 0x09 || c === 0x0a || c === 0x0d) {
      continue
    }
    if (
      c < 0x20 ||
      c === 0x7f ||
      (c >= 0x80 && c <= 0x9f) ||
      (c >= 0x202a && c <= 0x202e) ||
      (c >= 0x2066 && c <= 0x2069)
    ) {
      return true
    }
  }
  return false
}

export type NoteResult = { ok: true; note: string | null } | { ok: false; message: string }

/** Check, trim and normalise a note: empty becomes null. The check order matches the API (characters, trim, length). */
export function validateNote(raw: string): NoteResult {
  if (hasDisallowedCharacters(raw)) {
    return { ok: false, message: 'The note must not contain control or bidirectional override characters.' }
  }
  const trimmed = raw.trim()
  if (trimmed.length === 0) {
    return { ok: true, note: null }
  }
  if (trimmed.length > NOTE_MAX_LENGTH) {
    return { ok: false, message: `The note must be at most ${NOTE_MAX_LENGTH} characters (it has ${trimmed.length}).` }
  }
  return { ok: true, note: trimmed }
}
