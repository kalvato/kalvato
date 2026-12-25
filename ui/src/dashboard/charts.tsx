import { useLayoutEffect, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react'
import type { ChartData, Widget } from '../api'
import { firstWeekday, formatDay, formatNumber, formatStep } from '../lib/format'
import { cx, t } from '../lib/text'

export type Money = Pick<Widget, 'currency' | 'decimals'>

export const showNumber = (value: number | string, { currency, decimals }: Money) => formatNumber(value, {
  ...(currency ? { style: 'currency', currency } : {}),
  ...(decimals === undefined ? (currency ? {} : { maximumFractionDigits: 2 }) : { minimumFractionDigits: decimals, maximumFractionDigits: decimals }),
})

export const showShort = (value: number, { currency }: Money) =>
  formatNumber(value, { ...(currency ? { style: 'currency', currency } : {}), notation: 'compact', minimumFractionDigits: 0, maximumFractionDigits: 1 })

/** One series wears the brand color. More series wear fixed colors that stay apart for color-blind people too. */
const color = (index: number, count: number) => (count === 1 ? 'var(--kv-accent)' : `var(--kv-series-${index + 1})`)
const nameOf = (name?: string) => t(name ?? 'Value')

function useWidth() {
  const ref = useRef<HTMLDivElement>(null)
  const [width, setWidth] = useState(0)
  useLayoutEffect(() => {
    const observer = new ResizeObserver(([entry]) => setWidth(Math.floor(entry.contentRect.width)))
    observer.observe(ref.current!)
    return () => observer.disconnect()
  }, [])
  return [ref, width] as const
}

/** Round numbers for an axis, from the lowest value (or zero) to the highest. */
export function ticks(low: number, high: number, count = 4) {
  const [from, to] = [Math.min(0, low), Math.max(0, high) || (low < 0 ? 0 : 1)]
  const rough = (to - from) / count
  const power = 10 ** Math.floor(Math.log10(rough))
  const step = [1, 2, 2.5, 5, 10].find((size) => size * power >= rough)! * power
  const list = []
  for (let index = Math.floor(from / step); index <= Math.ceil(to / step - 1e-9); index++) list.push(index * step)
  return list
}

function Legend({ data }: { data: ChartData }) {
  if (data.series.length < 2) return null
  return (
    <ul className="mb-3 flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted">
      {data.series.map((series, index) => (
        <li key={index} className="flex items-center gap-1.5"><Key index={index} count={data.series.length} />{nameOf(series.name)}</li>
      ))}
    </ul>
  )
}

const Key = ({ index, count }: { index: number; count: number }) => <span aria-hidden className="size-2.5 shrink-0 rounded-sm" style={{ background: color(index, count) }} />

const height = 220
const edge = { top: 8, bottom: 24, end: 12 }

/** A line or columns over time. The arrow keys move from step to step. */
export function TimeChart({ data, widget }: { data: ChartData; widget: Widget }) {
  const [ref, width] = useWidth()
  const [active, setActive] = useState<number>()
  const { labels, series, unit } = data
  const isBar = widget.kind === 'bar'
  const isArea = widget.kind === 'area' && series.length > 1
  const isSum = isBar || isArea
  const count = labels.length
  const sums = labels.map((_, index) => series.reduce((sum, item) => sum + Math.max(0, item.values[index]), 0))
  const all = series.flatMap((item) => item.values)
  const axis = ticks(Math.min(0, ...all), isSum ? Math.max(0, ...sums) : Math.max(0, ...all))
  const names = axis.map((tick) => showShort(tick, widget))
  const start = Math.max(...names.map((name) => name.length)) * 6.6 + 12
  const [low, high] = [axis[0], axis[axis.length - 1]]
  const inner = Math.max(0, width - start - edge.end)
  const slot = inner / (isBar ? count : Math.max(1, count - 1))
  const x = (index: number) => start + (isBar ? slot * (index + 0.5) : count === 1 ? inner / 2 : slot * index)
  const y = (value: number) => edge.top + (1 - (value - low) / (high - low)) * (height - edge.top - edge.bottom)
  const every = Math.max(1, Math.ceil(count / Math.max(1, Math.floor(inner / 72))))

  const pick = (event: PointerEvent) => {
    const at = event.clientX - event.currentTarget.getBoundingClientRect().left - start
    setActive(Math.max(0, Math.min(count - 1, Math.round(at / slot - (isBar ? 0.5 : 0)))))
  }
  const move = (event: KeyboardEvent) => {
    const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key]
    if (event.key === 'Escape') setActive(undefined)
    if (!step) return
    event.preventDefault()
    setActive((now) => Math.max(0, Math.min(count - 1, (now ?? (step > 0 ? -1 : count)) + step)))
  }

  return (
    <>
      <Legend data={data} />
      {/* Time runs from left to right in every language. */}
      <div ref={ref} dir="ltr" className="relative" style={{ height }}>
        {width > 0 && (
          <svg
            width={width}
            height={height}
            role="img"
            aria-label={t('{name}, chart. Use the arrow keys to read the values.', { name: widget.title })}
            tabIndex={0}
            className="block max-w-full rounded"
            onPointerMove={pick}
            onPointerDown={pick}
            onPointerLeave={() => setActive(undefined)}
            onBlur={() => setActive(undefined)}
            onKeyDown={move}
          >
            {axis.map((tick, index) => (
              <g key={tick}>
                <line x1={start} x2={width - edge.end} y1={y(tick)} y2={y(tick)} stroke={tick === 0 ? 'var(--kv-control)' : 'var(--kv-line)'} strokeOpacity={tick === 0 ? 0.6 : 1} />
                <text x={start - 8} y={y(tick) + 4} textAnchor="end" className="fill-muted text-[11px] tabular-nums">{names[index]}</text>
              </g>
            ))}
            {labels.map((label, index) => index % every === 0 && (
              <text key={label} x={x(index)} y={height - 6} textAnchor={isBar || (index > 0 && index < count - 1) ? 'middle' : index ? 'end' : 'start'} className="fill-muted text-[11px]">{formatStep(label, unit)}</text>
            ))}
            {active !== undefined && !isBar && <line x1={x(active)} x2={x(active)} y1={edge.top} y2={height - edge.bottom} stroke="var(--kv-control)" />}
            {isBar ? <Columns data={data} active={active} x={x} y={y} size={Math.min(24, Math.max(1, slot - 2))} /> : isArea ? <Areas data={data} active={active} x={x} y={y} /> : series.map((item, index) => (
              <g key={index}>
                {series.length === 1 && low === 0 && count > 1 && <path d={`${path(item.values)}L${x(count - 1)},${y(0)}L${x(0)},${y(0)}Z`} fill={color(0, 1)} fillOpacity={widget.kind === 'area' ? 0.22 : 0.08} />}
                <path d={path(item.values)} fill="none" stroke={color(index, series.length)} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
                {(active !== undefined || count === 1) && <circle cx={x(active ?? 0)} cy={y(item.values[active ?? 0])} r={4} fill={color(index, series.length)} stroke="var(--kv-surface)" strokeWidth={2} />}
              </g>
            ))}
          </svg>
        )}
        {active !== undefined && (
          <Tip left={x(active)} width={width} title={formatStep(labels[active], unit, true)}>
            {series.map((item, index) => (series.length < 4 || item.values[active] !== 0) && (
              <Line key={index} mark={series.length > 1 && <Key index={index} count={series.length} />} name={series.length > 1 ? nameOf(item.name) : undefined} value={showNumber(item.values[active], widget)} />
            ))}
            {isSum && series.length > 1 && <Line name={t('Total')} value={showNumber(sums[active], widget)} />}
          </Tip>
        )}
      </div>
    </>
  )

  function path(values: number[]) {
    return values.map((value, index) => `${index ? 'L' : 'M'}${x(index).toFixed(1)},${y(value).toFixed(1)}`).join('')
  }
}

function Columns({ data: { labels, series }, active, x, y, size }: { data: ChartData; active?: number; x: (index: number) => number; y: (value: number) => number; size: number }) {
  return labels.map((label, index) => {
    let sum = 0
    const parts = series.map((item, place) => ({ place, value: item.values[index] })).filter((part) => part.value !== 0)
    return (
      <g key={label} opacity={active === undefined || active === index ? 1 : 0.45}>
        {parts.map(({ place, value }, order) => {
          const from = value > 0 ? sum : 0
          if (value > 0) sum += value
          const [top, bottom] = [y(Math.max(from + value, from)), y(Math.min(from + value, from))]
          const isLast = order === parts.length - 1
          const tall = Math.max(1, bottom - top - (order ? 2 : 0))
          const round = isLast && value > 0 ? Math.min(4, size / 2, tall) : 0
          const left = x(index) - size / 2
          return (
            <path
              key={place}
              fill={color(place, series.length)}
              d={`M${left},${top + tall}V${top + round}Q${left},${top} ${left + round},${top}H${left + size - round}Q${left + size},${top} ${left + size},${top + round}V${top + tall}Z`}
            />
          )
        })}
      </g>
    )
  })
}

/** Filled lines on top of each other. A thin gap in the color of the page keeps them apart. */
function Areas({ data: { labels, series }, active, x, y }: { data: ChartData; active?: number; x: (index: number) => number; y: (value: number) => number }) {
  const edges = series.reduce<number[][]>((list, item) => [...list, item.values.map((value, index) => list[list.length - 1][index] + Math.max(0, value))], [labels.map(() => 0)])
  const line = (values: number[]) => values.map((value, index) => `${x(index).toFixed(1)},${y(value).toFixed(1)}`)
  return (
    <>
      {series.map((_, index) => (
        <path key={index} d={`M${[...line(edges[index + 1]), ...line(edges[index]).reverse()].join('L')}Z`} fill={color(index, series.length)} fillOpacity={0.75} stroke="var(--kv-surface)" strokeWidth={1.5} strokeLinejoin="round" />
      ))}
      {active !== undefined && series.map((item, index) => item.values[active] > 0 && (
        <circle key={index} cx={x(active)} cy={y(edges[index + 1][active])} r={4} fill={color(index, series.length)} stroke="var(--kv-surface)" strokeWidth={2} />
      ))}
    </>
  )
}

/** One color from light to dark. Nothing has a gray square, so it stays apart from a little. */
const shade = (value: number, most: number) =>
  value <= 0 ? 'var(--kv-hover)' : `color-mix(in oklab, var(--kv-accent) ${[25, 45, 70, 100][Math.min(3, Math.floor((value / most) * 4))]}%, var(--kv-surface))`

/** A square for each day, or for each pair of values. */
export function Heatmap({ data, widget }: { data: ChartData; widget: Widget }) {
  const [active, setActive] = useState<string>()
  const { labels, series, unit } = data
  const most = Math.max(...series.flatMap((item) => item.values)) || 1
  const square = (name: string, value: number) => ({
    style: { background: shade(value, most) },
    title: `${name}: ${showNumber(value, widget)}`,
    onPointerEnter: () => setActive(`${name}: ${showNumber(value, widget)}`),
  })
  const isTime = !!unit
  const first = isTime ? (new Date(labels[0] + 'T00:00:00').getDay() - firstWeekday() + 7) % 7 : 0
  const months = labels.map((label, index) => ({ label, column: Math.floor((first + index) / 7) + 2 })).filter(({ label }) => label.endsWith('-01'))
  const weekday = (row: number) => formatDay(new Date(2026, 1, 1 + ((firstWeekday() + row) % 7)), { weekday: 'short' })
  return (
    <div onPointerLeave={() => setActive(undefined)}>
      <div className="overflow-x-auto" tabIndex={0} role="region" aria-label={widget.title}>
        {isTime ? (
          <div role="img" aria-label={widget.title} className="grid w-max gap-[3px] text-[11px] text-muted" style={{ gridTemplateRows: 'auto repeat(7, 0.875rem)', gridAutoColumns: '0.875rem', gridTemplateColumns: 'auto' }}>
            {months.map(({ label, column }) => <span key={label} className="w-0 whitespace-nowrap" style={{ gridRow: 1, gridColumn: column }}>{formatDay(new Date(label + 'T00:00:00'), { month: 'short' })}</span>)}
            {[0, 2, 4, 6].map((row) => <span key={row} className="pe-1.5 leading-3.5" style={{ gridRow: row + 2, gridColumn: 1 }}>{weekday(row)}</span>)}
            {labels.map((label, index) => (
              <span key={label} className="rounded-[3px]" {...square(formatStep(label, unit, true), series[0].values[index])} style={{ background: shade(series[0].values[index], most), gridRow: ((first + index) % 7) + 2, gridColumn: Math.floor((first + index) / 7) + 2 }} />
            ))}
          </div>
        ) : (
          <table className="w-full border-separate border-spacing-[3px] text-xs">
            <thead><tr><td />{series.map((item, index) => <th key={index} scope="col" className="px-1 pb-1 text-center font-normal text-muted">{nameOf(item.name)}</th>)}</tr></thead>
            <tbody>
              {labels.map((label, index) => (
                <tr key={label}>
                  <th scope="row" className="max-w-32 truncate pe-2 text-start font-normal">{t(label)}</th>
                  {series.map((item, place) => (
                    <td key={place} className="h-8 rounded-[3px] p-0 text-center" {...square(`${t(label)}, ${nameOf(item.name)}`, item.values[index])}>
                      <span className="rounded bg-surface px-1.5 py-0.5 text-ink tabular-nums">{showShort(item.values[index], widget)}</span>
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
      <div className="mt-3 flex min-h-5 flex-wrap items-center justify-between gap-x-4 gap-y-1 text-xs text-muted">
        <span className="text-ink">{active}</span>
        <span aria-hidden className="flex items-center gap-[3px]">
          <span className="me-1">0</span>
          {[0, 0.1, 0.3, 0.6, 1].map((part) => <span key={part} className="size-3 rounded-[3px]" style={{ background: shade(part * most, most) }} />)}
          <span className="ms-1">{showShort(most, widget)}</span>
        </span>
      </div>
    </div>
  )
}

/** Horizontal bars, so long names stay readable. */
export function BarChart({ data, widget }: { data: ChartData; widget: Widget }) {
  const { labels, series, hasOther } = data
  const isOther = (index: number) => !!hasOther && index === labels.length - 1
  const totals = labels.map((_, index) => series.reduce((sum, item) => sum + item.values[index], 0))
  const most = Math.max(...totals.filter((_, index) => !isOther(index)).map(Math.abs)) || 1
  return (
    <>
      <Legend data={data} />
      <ul className="flex flex-col gap-3">
        {labels.map((label, index) => (
          <li key={label}>
            <div className={cx('mb-1 flex justify-between gap-4', isOther(index) && 'text-muted')}>
              <span className="truncate">{t(label)}</span>
              <span className="tabular-nums">{showNumber(totals[index], widget)}</span>
            </div>
            {/* Everything else together would be longer than any bar and hide the differences. */}
            {!isOther(index) && <div aria-hidden className="flex h-2 gap-0.5">
              {series.map((item, place) => item.values[index] !== 0 && (
                <div
                  key={place}
                  title={`${series.length > 1 ? nameOf(item.name) : t(label)}: ${showNumber(item.values[index], widget)}`}
                  className="h-full min-w-0.5 last:rounded-e-[4px]"
                  style={{ width: `${(Math.abs(item.values[index]) / most) * 100}%`, background: color(place, series.length) }}
                />
              ))}
            </div>}
          </li>
        ))}
      </ul>
    </>
  )
}

export function PieChart({ data: { labels, series }, widget }: { data: ChartData; widget: Widget }) {
  const [active, setActive] = useState<number>()
  const values = (series[0]?.values ?? []).map((value) => Math.max(0, value))
  const total = values.reduce((sum, value) => sum + value, 0)
  const [radius, wide] = [58, 20]
  const round = 2 * Math.PI * radius
  let from = 0
  return (
    <div className="flex flex-wrap items-center gap-x-8 gap-y-4">
      <svg viewBox="-70 -70 140 140" className="size-40 shrink-0" aria-hidden onPointerLeave={() => setActive(undefined)}>
        {values.map((value, index) => {
          const part = total ? value / total : 0
          const start = from
          from += part
          return part > 0 && (
            <circle
              key={index}
              r={radius}
              fill="none"
              stroke={`var(--kv-series-${index + 1})`}
              strokeWidth={wide}
              strokeDasharray={`${Math.max(0.5, part * round - (part < 1 ? 2 : 0))} ${round}`}
              transform={`rotate(${start * 360 - 90})`}
              opacity={active === undefined || active === index ? 1 : 0.4}
              onPointerEnter={() => setActive(index)}
            />
          )
        })}
        <text textAnchor="middle" y={5} className="fill-ink font-heading text-[17px] font-semibold">{showShort(active === undefined ? total : values[active], widget)}</text>
      </svg>
      <ul className="flex min-w-44 flex-1 flex-col gap-2">
        {labels.map((label, index) => (
          <li key={label} onPointerEnter={() => setActive(index)} onPointerLeave={() => setActive(undefined)} className="flex items-center gap-2">
            <span aria-hidden className="size-2.5 shrink-0 rounded-sm" style={{ background: `var(--kv-series-${index + 1})` }} />
            <span className="min-w-0 flex-1 truncate">{t(label)}</span>
            <span className="tabular-nums">{showNumber(values[index], widget)}</span>
            <span className="w-11 text-end text-muted tabular-nums">{formatNumber(total ? values[index] / total : 0, { style: 'percent', maximumFractionDigits: 0 })}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}

/** The same values as a table, for screen readers and for copying. */
export function ChartTable({ data: { labels, series, unit }, widget }: { data: ChartData; widget: Widget }) {
  return (
    <div className="max-h-72 overflow-auto" tabIndex={0} role="region" aria-label={widget.title}>
      <table className="w-full">
        <thead className="sticky top-0 bg-surface">
          <tr className="border-b border-line text-start text-muted">
            <th scope="col" className="py-1.5 pe-4 text-start font-normal">{unit ? t('Date') : t('Name')}</th>
            {series.map((item, index) => <th key={index} scope="col" className="py-1.5 ps-4 text-end font-normal">{nameOf(item.name)}</th>)}
          </tr>
        </thead>
        <tbody>
          {labels.map((label, index) => (
            <tr key={label} className="border-b border-line last:border-0">
              <th scope="row" className="py-1.5 pe-4 text-start font-normal">{unit ? formatStep(label, unit, true) : t(label)}</th>
              {series.map((item, place) => <td key={place} className="py-1.5 ps-4 text-end tabular-nums">{showNumber(item.values[index], widget)}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** The shape of the last days beside a number. */
export function Spark({ points }: { points: number[] }) {
  if (points.length < 2) return null
  const [low, high] = [Math.min(0, ...points), Math.max(...points)]
  const d = points.map((value, index) => `${index ? 'L' : 'M'}${((index / (points.length - 1)) * 100).toFixed(2)},${(29 - ((value - low) / (high - low || 1)) * 28).toFixed(2)}`).join('')
  return (
    <svg aria-hidden viewBox="0 0 100 30" preserveAspectRatio="none" className="h-8 w-full">
      <path d={d} fill="none" stroke="var(--kv-control)" strokeWidth={1.5} strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
    </svg>
  )
}

function Tip({ left, width, title, children }: { left: number; width: number; title: string; children: ReactNode }) {
  const isRight = left > width / 2
  return (
    <div
      role="status"
      className={cx('pointer-events-none absolute top-0 z-10 min-w-32 rounded-lg border border-line bg-raised px-3 py-2 shadow-lg')}
      style={isRight ? { right: width - left + 12 } : { left: left + 12 }}
    >
      <p className="mb-1 text-xs whitespace-nowrap text-muted">{title}</p>
      {children}
    </div>
  )
}

function Line({ mark, name, value }: { mark?: ReactNode; name?: string; value: string }) {
  return (
    <p className="flex items-center gap-2 whitespace-nowrap">
      {mark}
      {name && <span className="me-4">{name}</span>}
      <span className="ms-auto font-medium tabular-nums">{value}</span>
    </p>
  )
}
