import type { ChartData, ChartPoint } from './chartApi'

export const RULE_LABELS: Record<number, string> = {
  1: 'Rule 1: one point beyond 3σ',
  2: 'Rule 2: two of three beyond 2σ',
  3: 'Rule 3: four of five beyond 1σ',
  4: 'Rule 4: eight in a row on one side',
}

export function ruleLabel(rule: number): string {
  return RULE_LABELS[rule] ?? `Rule ${rule}`
}

const WIDTH = 960
const MARGIN = { top: 16, right: 84, bottom: 44, left: 64 }
const I_HEIGHT = 300
const MR_HEIGHT = 170

type Scale = (v: number) => number

function linear(domainMin: number, domainMax: number, rangeMin: number, rangeMax: number): Scale {
  const span = domainMax - domainMin || 1
  return (v) => rangeMin + ((v - domainMin) / span) * (rangeMax - rangeMin)
}

/** "Nice" tick values covering [min, max]. */
export function ticks(min: number, max: number, count = 5): number[] {
  if (!Number.isFinite(min) || !Number.isFinite(max) || min === max) {
    return [min]
  }
  const raw = (max - min) / count
  const mag = 10 ** Math.floor(Math.log10(raw))
  const norm = raw / mag
  const step = (norm >= 5 ? 10 : norm >= 2 ? 5 : norm >= 1 ? 2 : 1) * mag
  const out: number[] = []
  for (let t = Math.ceil(min / step) * step; t <= max + step * 1e-9; t += step) {
    out.push(Number(t.toPrecision(12)))
  }
  return out
}

function formatNumber(v: number): string {
  const abs = Math.abs(v)
  const digits = abs >= 100 ? 1 : abs >= 10 ? 2 : 3
  return v.toFixed(digits)
}

function formatTime(iso: string): string {
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? iso : d.toISOString().slice(11, 19)
}

function timeTicks(points: ChartPoint[], count = 6): number[] {
  if (points.length <= 1) return points.map((_, i) => i)
  const step = Math.max(1, Math.round((points.length - 1) / (count - 1)))
  const out: number[] = []
  for (let i = 0; i < points.length; i += step) out.push(i)
  if (out[out.length - 1] !== points.length - 1 && points.length - 1 - out[out.length - 1] >= step / 2) {
    out.push(points.length - 1)
  }
  return out
}

function domain(values: number[], extra: number[]): [number, number] {
  const all = [...values, ...extra].filter(Number.isFinite)
  if (all.length === 0) return [0, 1]
  let min = Math.min(...all)
  let max = Math.max(...all)
  if (min === max) {
    min -= 1
    max += 1
  }
  const pad = (max - min) * 0.08
  return [min - pad, max + pad]
}

type PanelProps = {
  points: ChartPoint[]
  top: number
  height: number
  title: string
  value: (p: ChartPoint) => number | null
  lines: { value: number; label: string; kind: 'center' | 'limit' }[]
  sigmaLines?: { value: number; label: string }[]
  xTicks: number[]
  showXLabels: boolean
  mr?: boolean
}

function Panel({ points, top, height, title, value, lines, sigmaLines = [], xTicks, showXLabels, mr = false }: PanelProps) {
  const left = MARGIN.left
  const right = WIDTH - MARGIN.right
  const bottom = top + height
  const vals = points.map(value).filter((v): v is number => v !== null)
  const [min, max] = domain(vals, [...lines.map((l) => l.value), ...sigmaLines.map((l) => l.value)])
  const y = linear(min, max, bottom, top)
  const x = linear(0, Math.max(1, points.length - 1), left, right)

  const segments: string[] = []
  let current: string[] = []
  points.forEach((p, i) => {
    const v = value(p)
    if (v === null) {
      if (current.length) segments.push(current.join(' '))
      current = []
      return
    }
    current.push(`${current.length ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`)
  })
  if (current.length) segments.push(current.join(' '))

  return (
    <g className={mr ? 'chart-panel chart-panel-mr' : 'chart-panel'} data-testid={mr ? 'mr-panel' : 'i-panel'}>
      <text x={left} y={top - 4} className="chart-panel-title">{title}</text>
      {ticks(min, max).map((t) => (
        <g key={t}>
          <line x1={left} x2={right} y1={y(t)} y2={y(t)} className="chart-grid" />
          <text x={left - 8} y={y(t)} className="chart-axis-label" textAnchor="end" dominantBaseline="middle">{formatNumber(t)}</text>
        </g>
      ))}
      <line x1={left} x2={left} y1={top} y2={bottom} className="chart-axis" />
      <line x1={left} x2={right} y1={bottom} y2={bottom} className="chart-axis" />
      {sigmaLines.map((l) => (
        <line key={l.label} x1={left} x2={right} y1={y(l.value)} y2={y(l.value)} className="chart-sigma" data-testid={`sigma-${l.label}`} />
      ))}
      {lines.map((l) => (
        <g key={l.label}>
          <line
            x1={left}
            x2={right}
            y1={y(l.value)}
            y2={y(l.value)}
            className={l.kind === 'center' ? 'chart-center' : 'chart-limit'}
            data-testid={`line-${l.label}`}
          />
          <text x={right + 6} y={y(l.value)} className={l.kind === 'center' ? 'chart-center-label' : 'chart-limit-label'} dominantBaseline="middle">
            {l.label} {formatNumber(l.value)}
          </text>
        </g>
      ))}
      {segments.map((d, i) => (
        <path key={i} d={d} className="chart-series" />
      ))}
      {points.map((p, i) => {
        const v = value(p)
        if (v === null) return null
        const violated = !mr && p.rules.length > 0
        const label = `${formatTime(p.timestamp)} UTC: ${formatNumber(v)}${violated ? ` (${p.rules.map(ruleLabel).join('; ')})` : ''}`
        return violated ? (
          <g key={i} className="chart-violation" data-testid="violation-marker">
            <circle cx={x(i)} cy={y(v)} r={5.5}>
              <title>{label}</title>
            </circle>
            <text x={x(i)} y={y(v) - 9} textAnchor="middle" className="chart-violation-label">{p.rules.join(',')}</text>
          </g>
        ) : (
          <circle key={i} cx={x(i)} cy={y(v)} r={2.8} className="chart-point">
            <title>{label}</title>
          </circle>
        )
      })}
      {showXLabels
        ? xTicks.map((i) => (
            <text key={i} x={x(i)} y={bottom + 18} textAnchor="middle" className="chart-axis-label">{formatTime(points[i].timestamp)}</text>
          ))
        : null}
      {showXLabels ? (
        <text x={(left + right) / 2} y={bottom + 36} textAnchor="middle" className="chart-axis-title">Time (UTC)</text>
      ) : null}
    </g>
  )
}

export default function ControlChart({ chart }: { chart: ChartData }) {
  const { points, limits } = chart
  const hasMr = points.some((p) => p.movingRange !== null)
  const xTicks = timeTicks(points)
  const height = MARGIN.top + I_HEIGHT + (hasMr ? MR_HEIGHT + 28 : 0) + MARGIN.bottom
  const violations = points.filter((p) => p.rules.length > 0).length

  const iLines: PanelProps['lines'] = limits
    ? [
        { value: limits.ucl, label: 'UCL', kind: 'limit' },
        { value: limits.center, label: 'CL', kind: 'center' },
        { value: limits.lcl, label: 'LCL', kind: 'limit' },
      ]
    : []
  const sigma = limits && limits.sigma > 0
    ? [-2, -1, 1, 2].map((k) => ({ value: limits.center + k * limits.sigma, label: `${k > 0 ? '+' : ''}${k}σ` }))
    : []

  const summary = `Individuals control chart for ${chart.device} ${chart.characteristic}: ${points.length} points, ${violations} with rule violations${
    limits ? `, center ${formatNumber(limits.center)}, UCL ${formatNumber(limits.ucl)}, LCL ${formatNumber(limits.lcl)}` : ', no limits yet'
  }.`

  return (
    <svg
      className="control-chart"
      viewBox={`0 0 ${WIDTH} ${height}`}
      role="img"
      aria-label={summary}
      data-testid="control-chart"
    >
      <Panel
        points={points}
        top={MARGIN.top + 12}
        height={I_HEIGHT}
        title="Individuals"
        value={(p) => p.value}
        lines={iLines}
        sigmaLines={sigma}
        xTicks={xTicks}
        showXLabels={!hasMr}
      />
      {hasMr ? (
        <Panel
          points={points}
          top={MARGIN.top + 12 + I_HEIGHT + 40}
          height={MR_HEIGHT}
          title="Moving range"
          value={(p) => p.movingRange}
          lines={limits ? [{ value: limits.mrUcl, label: 'UCL', kind: 'limit' }] : []}
          xTicks={xTicks}
          showXLabels
          mr
        />
      ) : null}
    </svg>
  )
}
