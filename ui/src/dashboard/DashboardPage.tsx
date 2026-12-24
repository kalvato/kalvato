import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowDownRight, ArrowUpRight, ChartLine, Table2 } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { request, type ActivityData, type Answer, type ChartData, type Dashboard, type Meta, type NumberData, type Question, type SavedQuestion, type TableData, type Widget } from '../api'
import { formatAgo, formatDateTime, formatNumber } from '../lib/format'
import { Link, navigate, recordPath, useRoute } from '../lib/router'
import { cx, t } from '../lib/text'
import { useTitle } from '../lib/title'
import { Slot, useWidget } from '../plugins'
import { Cell, FileSource } from '../ui/Cell'
import { kinds } from '../record/History'
import { Button, Failure, Guard, Icon, Loading, Select } from '../ui/parts'
import { BarChart, ChartTable, Heatmap, PieChart, showNumber, showShort, Spark, TimeChart } from './charts'

type Period = { from?: string; to?: string }

export default function DashboardPage({ name }: { name: string }) {
  const { data, error, refetch } = useQuery({
    queryKey: ['dashboard', name],
    queryFn: ({ signal }) => request<Dashboard>('GET', `dashboards/${encodeURIComponent(name)}`, undefined, signal),
  })
  const { path, query } = useRoute()
  const hasQuestions = useQueryClient().getQueryData<Meta>(['meta'])?.hasQuestions
  useTitle(data?.title)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  const period = { from: query.get('from') ?? undefined, to: query.get('to') ?? undefined }
  const change = ({ from, to }: Period) => {
    const next = new URLSearchParams(Object.entries({ from, to }).filter(([, value]) => value) as [string, string][])
    navigate(path + (next.size ? `?${next}` : ''), { replace: true })
  }
  return (
    <>
      <div className="mb-6 flex flex-wrap items-center gap-x-6 gap-y-3">
        <h1 className="font-heading text-2xl font-semibold">{data.title}</h1>
        {data.days && <PeriodPicker days={data.days} period={period} change={change} />}
      </div>
      <Slot name="dashboard.top" />
      {data.widgets.length === 0 && <p className="text-muted">{t('There is nothing here yet.')}</p>}
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        {data.widgets.map((widget) => <Guard key={widget.name}><WidgetCard dashboard={data} widget={widget} period={widget.hasPeriod ? period : {}} /></Guard>)}
        {hasQuestions && <Questions dashboard={data.name} />}
      </div>
    </>
  )
}

const iso = (date: Date) => date.toISOString().slice(0, 10)
const daysAgo = (days: number) => iso(new Date(Date.now() - days * 86_400_000))

function PeriodPicker({ days, period, change }: { days: number; period: Period; change: (period: Period) => void }) {
  const [isOwn, setIsOwn] = useState(false)
  const choices = [...new Set([7, 30, 90, 365, days])].sort((a, b) => a - b)
  const today = daysAgo(0)
  const known = !period.from && !period.to ? days : period.to ? undefined : choices.find((count) => daysAgo(count - 1) === period.from)
  const shown = isOwn || known === undefined ? 'own' : String(known)
  const from = period.from ?? daysAgo(days - 1)
  return (
    <div className="ms-auto flex flex-wrap items-center gap-2">
      {shown === 'own' && (
        <>
          <input type="date" aria-label={t('From')} className="field w-auto" value={from} max={period.to ?? today} onChange={(event) => event.target.value && change({ ...period, from: event.target.value })} />
          <span aria-hidden className="text-muted">–</span>
          <input type="date" aria-label={t('To')} className="field w-auto" value={period.to ?? today} min={from} onChange={(event) => event.target.value && change({ from, to: event.target.value })} />
        </>
      )}
      <Select
        label={t('Period')}
        value={shown}
        onChange={(value) => {
          setIsOwn(value === 'own')
          if (value !== 'own') change(+value === days ? {} : { from: daysAgo(+value - 1) })
        }}
      >
        {choices.map((count) => <option key={count} value={count}>{t('Last {count} days', { count: formatNumber(count) })}</option>)}
        <option value="own">{t('Own period')}</option>
      </Select>
    </div>
  )
}

const spans = ['', '', 'sm:col-span-2', 'sm:col-span-2 xl:col-span-3', 'sm:col-span-2 xl:col-span-4']

function WidgetCard({ dashboard, widget, period }: { dashboard: Dashboard; widget: Widget; period: Period }) {
  const [asTable, setAsTable] = useState(false)
  const { data, error, isPlaceholderData, refetch } = useQuery({
    queryKey: ['widget', dashboard.name, widget.name, period],
    queryFn: ({ signal }) => request<{ data: unknown }>('POST', `dashboards/${encodeURIComponent(dashboard.name)}/widgets/${encodeURIComponent(widget.name)}`, period, signal),
    enabled: widget.kind !== 'note',
    placeholderData: keepPreviousData,
    refetchInterval: dashboard.refreshSeconds ? dashboard.refreshSeconds * 1000 : false,
  })
  const isChart = ['line', 'bar', 'pie', 'area', 'heatmap'].includes(widget.kind)
  return (
    <section aria-label={widget.title} className={cx('flex h-full min-w-0 flex-col rounded-xl border border-line bg-surface p-5', spans[widget.span])}>
      <div className="flex items-start gap-2">
        <div className="min-w-0 flex-1">
          <h2 className={widget.kind === 'number' ? 'text-muted' : 'font-heading font-semibold'}>{widget.title}</h2>
          {widget.text && widget.kind !== 'note' && <p className="text-xs text-muted">{widget.text}</p>}
        </div>
        {widget.icon && <Icon name={widget.icon} className="mt-0.5 size-4.5 shrink-0 text-muted" />}
        {isChart && (
          <Button look="quiet" square className="-me-2 -mt-1.5" aria-label={asTable ? t('Show as chart') : t('Show as table')} title={asTable ? t('Show as chart') : t('Show as table')} onClick={() => setAsTable(!asTable)}>
            {asTable ? <ChartLine aria-hidden className="size-4" /> : <Table2 aria-hidden className="size-4" />}
          </Button>
        )}
      </div>
      <div className={cx('mt-1 flex-1 transition-opacity', isPlaceholderData && 'opacity-60')}>
        {widget.kind === 'note' ? <div className="flex flex-col gap-2">{widget.text?.split(/\n\s*\n/).map((part, index) => <p key={index} className="whitespace-pre-line">{part}</p>)}</div>
          : error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : <Result data={data.data} widget={widget} asTable={asTable} />}
      </div>
      {widget.links && (
        <ul className="mt-3 flex flex-wrap gap-x-5 gap-y-1">
          {widget.links.map(({ label, address }) => (
            <li key={address}>{/^[a-z]+:/i.test(address) ? <a href={address} rel="noreferrer" className="font-medium underline decoration-control underline-offset-4 hover:decoration-current">{label}</a> : <Link to={address} className="font-medium underline decoration-control underline-offset-4 hover:decoration-current">{label}</Link>}</li>
          ))}
        </ul>
      )}
    </section>
  )
}

/** Draws the data of a widget or of an answer. */
export function Result({ data, widget, asTable = false }: { data: unknown; widget: Widget; asTable?: boolean }): ReactNode {
  if (widget.kind === 'number') return <NumberWidget data={data as NumberData} widget={widget} />
  if (widget.kind === 'table') return <TableWidget data={data as TableData} widget={widget} />
  if (widget.kind === 'feed') return <Feed data={data as TableData} widget={widget} />
  if (widget.kind === 'activity') return <Activity data={data as ActivityData} />
  if (widget.kind === 'custom') return <CustomWidget data={data} widget={widget} />
  const chart = data as ChartData
  const isEmpty = !chart.series.some((series) => series.values.some((value) => value !== 0))
  if (isEmpty) return <p className="flex h-40 items-center justify-center text-muted">{t('No data for this period.')}</p>
  if (asTable) return <ChartTable data={chart} widget={widget} />
  return <div className="mt-3">{widget.kind === 'pie' ? <PieChart data={chart} widget={widget} /> : widget.kind === 'heatmap' ? <Heatmap data={chart} widget={widget} /> : chart.unit ? <TimeChart data={chart} widget={widget} /> : <BarChart data={chart} widget={widget} />}</div>
}

/** An answer looks like a widget. */
export const answerWidget = ({ question, currency, decimals }: Answer, title: string): Widget =>
  ({ name: title, title, kind: question.show, span: question.show === 'table' ? 4 : question.show === 'number' ? 1 : 2, currency, decimals, lowerIsBetter: false, hasPeriod: false, resource: question.resource })

/** The address of a question. It holds the whole question, so that it can be kept and sent to others. */
export const questionPath = (question: Question) => `-/ask?q=${encodeURIComponent(JSON.stringify(question))}`

/** Questions that people put on this dashboard. Each one keeps its own period. */
function Questions({ dashboard }: { dashboard: string }) {
  const { data = [] } = useQuery({
    queryKey: ['questions', dashboard],
    queryFn: ({ signal }) => request<SavedQuestion[]>('GET', `ask/saved?dashboard=${encodeURIComponent(dashboard)}`, undefined, signal),
  })
  return data.map((item) => <Guard key={item.id}><QuestionCard item={item} /></Guard>)
}

function QuestionCard({ item }: { item: SavedQuestion }) {
  const { data, error, refetch } = useQuery({
    queryKey: ['answer', JSON.stringify(item.question)],
    queryFn: ({ signal }) => request<Answer>('POST', 'ask/answer', item.question, signal),
  })
  const span = item.question.show === 'table' ? 4 : item.question.show === 'number' ? 1 : 2
  return (
    <section aria-label={item.name} className={cx('flex h-full min-w-0 flex-col rounded-xl border border-line bg-surface p-5', spans[span])}>
      <h2 className={item.question.show === 'number' ? 'text-muted' : 'font-heading font-semibold'}><Link to={questionPath(item.question)} className="hover:text-accent">{item.name}</Link></h2>
      <div className="mt-1 flex-1">
        {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : <Result data={data.data} widget={answerWidget(data, item.name)} />}
      </div>
    </section>
  )
}

function NumberWidget({ data, widget }: { data: NumberData; widget: Widget }) {
  const [now, before] = [Number(data.value ?? 0), Number(data.previous ?? 0)]
  const change = before ? (now - before) / Math.abs(before) : undefined
  const isGood = change !== undefined && change > 0 !== widget.lowerIsBetter
  const Arrow = change !== undefined && change < 0 ? ArrowDownRight : ArrowUpRight
  const full = showNumber(data.value === null || data.value === undefined ? 0 : (data.value as number | string), widget)
  return (
    <div className="flex h-full flex-col">
      <p className="font-heading text-[1.75rem] leading-tight font-semibold" title={full}>
        {full.length > 11 ? <><span aria-hidden>{showShort(now, widget)}</span><span className="sr-only">{full}</span></> : full}
      </p>
      {data.previous !== undefined && (
        <p className="mt-1 flex flex-wrap items-center gap-x-1.5 text-xs text-muted">
          {change !== undefined && Math.abs(change) >= 0.0005 && (
            <span className={cx('inline-flex items-center gap-0.5 font-medium', isGood ? 'text-ok' : 'text-danger')}>
              <Arrow aria-hidden className="size-3.5" />
              <span className="sr-only">{change > 0 ? t('Up') : t('Down')}</span>
              {formatNumber(Math.abs(change), { style: 'percent', maximumFractionDigits: 1 })}
            </span>
          )}
          {t('Before: {value}', { value: showShort(before, widget) })}
        </p>
      )}
      {data.goal !== undefined && data.goal !== null && <Goal now={now} goal={Number(data.goal)} widget={widget} />}
      {data.points && <div className="mt-auto pt-3"><Spark points={data.points} /></div>}
    </div>
  )
}

function Goal({ now, goal, widget }: { now: number; goal: number; widget: Widget }) {
  const part = goal ? now / goal : 0
  const text = t('{part} of {goal}', { part: formatNumber(part, { style: 'percent', maximumFractionDigits: 0 }), goal: showShort(goal, widget) })
  return (
    <div className="mt-3">
      <div role="progressbar" aria-label={t('Goal')} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(Math.max(0, Math.min(1, part)) * 100)} aria-valuetext={text} className="h-1.5 overflow-hidden rounded-full bg-line">
        <div className="h-full rounded-full bg-accent" style={{ width: `${Math.max(0, Math.min(1, part)) * 100}%` }} />
      </div>
      <p aria-hidden className="mt-1 text-xs text-muted">{text}</p>
    </div>
  )
}

const nothing = () => <p className="flex h-40 items-center justify-center text-muted">{t('There is nothing here yet.')}</p>
const When = ({ at }: { at: string }) => <time dateTime={at} title={formatDateTime(at)} className="shrink-0 text-xs whitespace-nowrap text-muted">{formatAgo(at)}</time>

/** The newest records. The first column is the time. */
function Feed({ data: { columns, rows }, widget }: { data: TableData; widget: Widget }) {
  if (!rows.length) return nothing()
  const time = columns.find((column) => column.relative)
  const rest = columns.filter((column) => column !== time)
  return (
    <FileSource value={`resources/${widget.resource}`}>
      <ul className="mt-2 divide-y divide-line">
        {rows.map((row) => (
          <li key={row.key} className="py-2.5">
            <div className="flex items-baseline justify-between gap-3">
              <Link to={recordPath(widget.resource!, row.key)} className="min-w-0 truncate font-medium hover:text-accent">{row.title}</Link>
              {time && row.values[time.name] ? <When at={String(row.values[time.name])} /> : null}
            </div>
            {rest.length > 0 && <div className="mt-0.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-muted">{rest.map((column) => <Cell key={column.name} column={column} record={row} />)}</div>}
          </li>
        ))}
      </ul>
    </FileSource>
  )
}

function Activity({ data }: { data: ActivityData }) {
  if (!data.length) return nothing()
  return (
    <ul className="mt-2 divide-y divide-line">
      {data.map((entry, index) => (
        <li key={index} className="py-2.5">
          <div className="flex items-baseline justify-between gap-3">
            {entry.kind === 'removed'
              ? <span className="min-w-0 truncate font-medium">{entry.title}</span>
              : <Link to={recordPath(entry.resource, entry.key)} className="min-w-0 truncate font-medium hover:text-accent">{entry.title}</Link>}
            <When at={entry.at} />
          </div>
          <p className="mt-0.5 text-muted">{[entry.label, t(kinds[entry.kind].label), entry.user].filter(Boolean).join(' · ')}</p>
        </li>
      ))}
    </ul>
  )
}

function TableWidget({ data: { columns, rows }, widget }: { data: TableData; widget: Widget }) {
  if (!rows.length) return <p className="flex h-40 items-center justify-center text-muted">{t('There is nothing here yet.')}</p>
  const isNumber = (kind: string) => kind === 'number' || kind === 'money'
  return (
    <FileSource value={`resources/${widget.resource}`}>
      <div className="relative mt-2 overflow-x-auto" tabIndex={0} role="region" aria-label={widget.title}>
        <table className="w-full">
          <thead>
            <tr className="border-b border-line text-muted">
              {columns.map((column) => <th key={column.name} scope="col" className={cx('py-1.5 pe-4 font-normal whitespace-nowrap last:pe-0', isNumber(column.kind) ? 'text-end' : 'text-start')}>{column.label}</th>)}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.key} className="border-b border-line last:border-0">
                {columns.map((column, index) => (
                  <td key={column.name} className={cx('py-2 pe-4 last:pe-0', isNumber(column.kind) && 'text-end tabular-nums')}>
                    {index === 0
                      ? <Link to={recordPath(widget.resource!, row.key)} className="font-medium hover:text-accent"><Cell column={{ ...column, linksTo: undefined }} record={row} /></Link>
                      : <Cell column={column} record={row} />}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </FileSource>
  )
}

function CustomWidget({ data, widget }: { data: unknown; widget: Widget }) {
  const Custom = useWidget(widget.component ?? '')
  return Custom ? <Custom data={data} title={widget.title} /> : <p className="text-muted">{t('The component “{name}” is not loaded.', { name: widget.component ?? '' })}</p>
}
