/** Readable Western Electric rule descriptions, keyed by rule number. */
export const RULE_LABELS: Record<number, string> = {
  1: 'Rule 1: one point beyond 3σ',
  2: 'Rule 2: two of three beyond 2σ',
  3: 'Rule 3: four of five beyond 1σ',
  4: 'Rule 4: eight in a row on one side',
}

export function ruleLabel(rule: number): string {
  return RULE_LABELS[rule] ?? `Rule ${rule}`
}
