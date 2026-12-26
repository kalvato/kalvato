import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Calendar as CalendarIcon, ChevronLeft, ChevronRight, GripVertical, Kanban, LayoutGrid, ListTree, Table2 } from 'lucide-react'
import { useRef, useState, type DragEvent, type ReactNode } from 'react'
import { ActionMenu, type MenuEntry } from '../actions/Menu'
import { refresh } from '../actions/useActions'
import { request, type Choice, type Column, type ListData, type RecordData, type Schema, type Value, type Way, type WayKind } from '../api'
import { dayText, formatDay, formatNumber, formatTime, monthOf } from '../lib/format'
import { Link, recordPath } from '../lib/router'
import { cx, t } from '../lib/text'
import { Cell } from '../ui/Cell'
import { Badge, Button, Failure, Icon, Loading, Popover } from '../ui/parts'
import { toast } from '../ui/toast'
import { toRequest, type ListState } from './state'

type Common = {
  schema: Schema
  source: string
  state: ListState
  columns: Column[]
  /** The resource whose page a record opens. */
  opens?: string
  menuFor: (record: RecordData) => MenuEntry[]
}

const icons = { table: Table2, cards: LayoutGrid, board: Kanban, calendar: CalendarIcon, tree: ListTree }
const names = { table: 'Table', cards: 'Cards', board: 'Board', calendar: 'Calendar', tree: 'Tree' } // texts

/** Chooses between the table and the other ways to look at a list. */
export function WayPicker({ ways, value, onChange }: { ways: WayKind[]; value: WayKind; onChange: (way: WayKind) => void }) {
  return (
    <div role="group" aria-label={t('Show as')} className="flex gap-0.5 rounded-lg border border-line p-0.5">
      {ways.map((way) => {
        const Sign = icons[way]
        return (
          <button key={way} type="button" aria-pressed={way === value} aria-label={t(names[way])} title={t(names[way])} onClick={() => onChange(way)} className={cx('flex size-7 items-center justify-center rounded-md', way === value ? 'bg-hover text-ink' : 'text-muted hover:text-ink')}>
            <Sign aria-hidden className="size-4" />
          </button>
        )
      })}
    </div>
  )
}

/** The tabs above a list, with the number of records behind each one. */
export function ListTabs({ schema, source, value, onChange }: { schema: Schema; source: string; value?: string; onChange: (tab?: string) => void }) {
  const { data } = useQuery({
    queryKey: ['tabs', source],
    queryFn: ({ signal }) => request<Record<string, ListData['total']>>('GET', `${source}/tabs`, undefined, signal),
  })
  const active = value ?? schema.tabs[0].name
  return (
    <nav aria-label={t('Parts of the list')} className="flex gap-1 overflow-x-auto overflow-y-hidden border-b border-line">
      {schema.tabs.map((tab, index) => {
        const count = data?.[tab.name]
        return (
          <button
            key={tab.name}
            type="button"
            aria-current={tab.name === active ? 'true' : undefined}
            onClick={() => onChange(index === 0 ? undefined : tab.name)}
            className={cx('-mb-px inline-flex items-center gap-2 border-b-2 px-3 py-2 font-medium whitespace-nowrap outline-offset-[-2px]', tab.name === active ? 'border-accent text-ink' : 'border-transparent text-muted hover:text-ink')}
          >
            {tab.icon && <Icon name={tab.icon} />}
            {tab.label}
            {count && <span className={cx('badge min-w-6 justify-center px-1.5! text-xs tabular-nums', `tone-${tab.tone}`)}>{formatNumber(count.value)}{!count.isExact && '+'}</span>}
          </button>
        )
      })}
    </nav>
  )
}

/** Changes one value of a record from the list, and loads the list again. */
function useMove(source: string) {
  const client = useQueryClient()
  const [moving, setMoving] = useState<string>()
  const run = async (record: RecordData, work: () => Promise<unknown>) => {
    setMoving(record.key)
    try {
      await work()
    } catch (error) {
      const { errors, message } = error as Error & { errors?: Record<string, string[]> }
      toast(Object.values(errors ?? {})[0]?.[0] ?? message, 'danger')
    }
    await refresh(client)
    setMoving(undefined)
  }
  return {
    moving,
    save: (record: RecordData, values: Record<string, Value>) => run(record, () => request('PUT', `${source}/records/${encodeURIComponent(record.key)}`, { values })),
    order: (record: RecordData, place: { before?: string; after?: string; step?: number }, values?: Record<string, Value>) => run(record, async () => {
      if (values) await request('PUT', `${source}/records/${encodeURIComponent(record.key)}`, { values })
      await request('POST', `${source}/order`, { key: record.key, ...place })
    }),
  }
}

/** Moves a record in the order of its list. */
export const useOrderOf = (source: string) => useMove(source)

const canMove = (record: RecordData) => record.abilities.includes('update')

function Title({ record, opens, className }: { record: RecordData; opens?: string; className?: string }) {
  return opens
    ? <Link to={recordPath(opens, record.key)} draggable={false} className={cx('rounded font-medium hover:underline', className)}>{record.title}</Link>
    : <span className={cx('font-medium', className)}>{record.title}</span>
}

const pictures: Column['kind'][] = ['image', 'avatar', 'images']

/** One record as a card: its picture, its name and the first few values. */
function Card({ record, columns, schema, opens, menu, picture, children, hide, dense }: {
  record: RecordData; columns: Column[]; schema: Schema; opens?: string; menu: MenuEntry[]; picture?: boolean; children?: ReactNode
  /** A value that the place of the card already tells. */
  hide?: string
  dense?: boolean
}) {
  const image = schema.columns.find((column) => pictures.includes(column.kind))
  const rest = columns.filter((column) => column !== image && column.name !== hide && record.values[column.name] !== record.title && record.values[column.name] !== null && record.values[column.name] !== undefined && record.values[column.name] !== '').slice(0, dense ? 3 : 5)
  return (
    <div className="flex min-w-0 flex-1 flex-col">
      {picture && image && (
        <div className="flex h-36 items-center justify-center overflow-hidden rounded-t-xl bg-hover [&_img]:size-full [&_img]:max-h-none [&_img]:rounded-none [&_img]:object-cover">
          {record.values[image.name] ? <Cell column={image} record={record} full /> : schema.icon && <Icon name={schema.icon} className="size-8 text-muted" />}
        </div>
      )}
      <div className={cx('flex flex-1 flex-col gap-2', dense ? 'p-2.5' : 'p-3.5')}>
        <div className="flex items-start gap-1">
          <div className="min-w-0 flex-1 break-words"><Title record={record} opens={opens} /></div>
          {menu.length > 0 && <div className="-me-1.5 -mt-1.5"><ActionMenu label={t('Tools for {name}', { name: record.title })} entries={menu} /></div>}
        </div>
        {rest.length > 0 && (
          <dl className="grid gap-1 text-[0.8125rem]">
            {rest.map((column) => (
              <div key={column.name} className="flex min-w-0 items-baseline justify-between gap-3">
                <dt className="shrink-0 text-muted">{column.label}</dt>
                <dd className="min-w-0 truncate text-end"><Cell column={dense ? { ...column, description: undefined } : column} record={record} /></dd>
              </div>
            ))}
          </dl>
        )}
        {children}
      </div>
    </div>
  )
}

const toneClass = (record: RecordData) => (record.tone && record.tone !== 'neutral' ? `tone-${record.tone} border-s-3 border-s-(--tone)` : '')

/** The records of this page as cards. */
export function Cards({ schema, columns, opens, menuFor, data, picked, onPick }: Common & {
  data: ListData
  picked?: (key: string) => boolean
  onPick: (key: string, on: boolean) => void
}) {
  return (
    <ul className="grid grid-cols-[repeat(auto-fill,minmax(min(100%,15rem),1fr))] gap-4 py-4">
      {data.rows.map((record) => (
        <li key={record.key} className={cx('relative flex rounded-xl border bg-surface', picked?.(record.key) ? 'border-accent' : 'border-line', toneClass(record))}>
          {picked && (
            <label className="absolute start-2 top-2 z-1 flex size-7 items-center justify-center rounded-md bg-surface/90">
              <input type="checkbox" aria-label={t('Pick {name}', { name: record.title })} className="block size-4 accent-solid" checked={picked(record.key)} onChange={(event) => onPick(record.key, event.target.checked)} />
            </label>
          )}
          <Card record={record} columns={columns} schema={schema} opens={opens} menu={menuFor(record)} picture />
        </li>
      ))}
    </ul>
  )
}

type Dragged = { record: RecordData; from: string }

/** A column for every choice. */
export function Board(props: Common & { way: Way }) {
  const { way, source } = props
  const dragged = useRef<Dragged>(undefined)
  const move = useMove(source)
  const none: Choice = { value: '', label: t('Empty'), tone: 'neutral' }
  const choices = [...(way.canBeEmpty ? [none] : []), ...way.choices!]
  return (
    <div className="flex snap-x gap-3 overflow-x-auto py-4" role="group" aria-label={t('Board')}>
      {choices.map((choice) => <BoardColumn key={String(choice.value)} {...props} choice={choice} choices={choices} dragged={dragged} move={move} />)}
    </div>
  )
}

const boardStep = 20

function BoardColumn({ schema, source, state, columns, opens, menuFor, way, choice, choices, dragged, move }: Common & {
  way: Way; choice: Choice; choices: Choice[]; dragged: { current?: Dragged }; move: ReturnType<typeof useMove>
}) {
  const [size, setSize] = useState(boardStep)
  const [isOver, setIsOver] = useState(false)
  const id = String(choice.value)
  const valueOf = (item: Choice) => (item.value === '' ? null : item.value)
  const body = { ...toRequest(state, schema), groupBy: undefined, page: 1, pageSize: size, part: { kind: 'board', value: valueOf(choice) } }
  const { data, error, refetch } = useQuery({
    queryKey: ['list', source, body],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, body, signal),
    placeholderData: keepPreviousData,
  })
  const drop = (event: DragEvent) => {
    event.preventDefault()
    setIsOver(false)
    const item = dragged.current
    if (item && item.from !== id) void move.save(item.record, { [way.field!]: valueOf(choice) })
  }
  return (
    <section
      aria-label={choice.label}
      onDragOver={(event) => { if (dragged.current) { event.preventDefault(); setIsOver(true) } }}
      onDragLeave={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node)) setIsOver(false) }}
      onDrop={drop}
      className={cx('flex w-72 max-w-[85vw] shrink-0 snap-start flex-col rounded-xl p-2 transition-colors', isOver ? 'bg-accent/10' : 'bg-side')}
    >
      <h2 className="flex items-center justify-between gap-2 px-1 pt-1 pb-2.5"><Badge choice={choice} /><span className="text-xs text-muted tabular-nums">{data && formatNumber(data.total.value)}{data && !data.total.isExact && '+'}</span></h2>
      {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : (
        <ul className="flex min-h-16 flex-col gap-2">
          {data.rows.map((record) => {
            const isMovable = !!way.field && canMove(record)
            return (
              <li
                key={record.key}
                draggable={isMovable}
                onDragStart={(event) => { dragged.current = { record, from: id }; event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', record.title) }}
                onDragEnd={() => { dragged.current = undefined }}
                className={cx('flex rounded-lg border border-line bg-surface shadow-xs', isMovable && 'cursor-grab', move.moving === record.key && 'opacity-50', toneClass(record))}
              >
                <Card
                  dense
                  record={record}
                  columns={columns}
                  schema={schema}
                  opens={opens}
                  hide={columns.find((column) => column.choices && column.choices.length === way.choices!.length && String(record.values[column.name] ?? '') === id)?.name}
                  menu={[
                    ...menuFor(record),
                    ...(isMovable ? choices.filter((item) => item !== choice).map((item) => ({ label: t('Move to {name}', { name: item.label }), icon: 'arrow-right-left', run: () => void move.save(record, { [way.field!]: valueOf(item) }) })) : []),
                  ]}
                />
              </li>
            )
          })}
          {data.rows.length === 0 && <li className="px-1 py-3 text-muted">{t('Nothing here.')}</li>}
        </ul>
      )}
      {data?.hasMore && size < 200 && <Button look="quiet" className="mt-2" onClick={() => setSize(Math.min(200, size * 2))}>{t('Show more')}</Button>}
    </section>
  )
}

const day = (text: string) => new Date(text.length === 10 ? `${text}T00:00:00` : text)

/** A month with the records on their days. */
export function Calendar({ schema, source, state, columns, opens, menuFor, way, change }: Common & { way: Way; change: (change: Partial<ListState>) => void }) {
  const month = monthOf(state.day ? day(state.day) : new Date())
  const { days } = month
  const last = new Date(days[days.length - 1].getFullYear(), days[days.length - 1].getMonth(), days[days.length - 1].getDate() + 1)
  const edge = (date: Date) => (way.type === 'date' ? dayText(date) : date.toISOString())
  const body = { ...toRequest(state, schema), groupBy: undefined, sort: undefined, page: 1, pageSize: 200, part: { kind: 'calendar', from: edge(days[0]), to: edge(last) } }
  const { data, error, refetch, isPlaceholderData } = useQuery({
    queryKey: ['list', source, body],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, body, signal),
    placeholderData: keepPreviousData,
  })
  const dragged = useRef<RecordData>(undefined)
  const [over, setOver] = useState<string>()
  const move = useMove(source)
  const today = dayText(new Date())
  const rows = [...(data?.rows ?? [])].filter((record) => record.start).sort((a, b) => a.start!.localeCompare(b.start!))
  const on = (date: Date) => {
    const text = dayText(date)
    return rows.filter((record) => dayText(day(record.start!)) <= text && text <= dayText(day(record.end && record.end > record.start! ? record.end : record.start!)))
  }
  const drop = (date: Date) => {
    const record = dragged.current
    setOver(undefined)
    if (!record) return
    const start = day(record.start!)
    const shift = Math.round((+date - +new Date(start.getFullYear(), start.getMonth(), start.getDate())) / 86_400_000)
    if (!shift) return
    const later = (text: string) => {
      const next = day(text)
      next.setDate(next.getDate() + shift)
      return text.length === 10 ? dayText(next) : next.toISOString()
    }
    void move.save(record, { [way.field!]: later(record.start!), ...(way.endField && record.end ? { [way.endField]: later(record.end) } : {}) })
  }
  const entry = (record: RecordData, date: Date) => {
    const isFirst = dayText(day(record.start!)) === dayText(date)
    const time = way.type === 'date' || !isFirst ? undefined : formatTime(day(record.start!).toTimeString().slice(0, 5))
    const inside = <>{time && <span className="text-muted tabular-nums">{time} </span>}{record.title}</>
    const look = cx('block truncate rounded px-1.5 py-0.5 text-start text-xs leading-5', `tone-${record.tone && record.tone !== 'neutral' ? record.tone : 'primary'} bg-(--tone)/12`, move.moving === record.key && 'opacity-50')
    return (
      <div
        key={record.key}
        draggable={!!way.field && canMove(record) && isFirst}
        onDragStart={(event) => { dragged.current = record; event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', record.title) }}
        onDragEnd={() => { dragged.current = undefined; setOver(undefined) }}
      >
        {opens ? <Link to={recordPath(opens, record.key)} draggable={false} title={record.title} className={cx(look, 'hover:bg-(--tone)/20')}>{inside}</Link> : <span title={record.title} className={look}>{inside}</span>}
      </div>
    )
  }
  const go = (date?: Date) => change({ day: date && dayText(date) })
  const busy = days.filter((date) => date >= month.first && date < month.next && on(date).length > 0)

  return (
    <div className="py-4">
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <h2 aria-live="polite" className="me-auto text-lg font-semibold">{month.title}</h2>
        <Button onClick={() => go()}>{t('Today')}</Button>
        <Button square aria-label={t('Previous month')} onClick={() => go(month.previous)}><ChevronLeft aria-hidden className="size-4 rtl:rotate-180" /></Button>
        <Button square aria-label={t('Next month')} onClick={() => go(month.next)}><ChevronRight aria-hidden className="size-4 rtl:rotate-180" /></Button>
      </div>
      {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : (
        <div className={cx('transition-opacity', isPlaceholderData && 'opacity-60')}>
          {data.hasMore && <p className="mb-3 text-muted">{t('Only the first {count} records of this month are shown. Use a filter to see fewer.', { count: formatNumber(data.rows.length) })}</p>}
          <table className="hidden w-full table-fixed border-collapse border border-line md:table">
            <thead>
              <tr>{days.slice(0, 7).map((date) => <th key={+date} scope="col" className="border border-line px-2 py-1.5 text-start text-xs font-medium text-muted"><abbr title={formatDay(date, { weekday: 'long' })} className="no-underline">{formatDay(date, { weekday: 'short' })}</abbr></th>)}</tr>
            </thead>
            <tbody>
              {Array.from({ length: days.length / 7 }, (_, week) => (
                <tr key={week}>
                  {days.slice(week * 7, week * 7 + 7).map((date) => {
                    const list = on(date)
                    const text = dayText(date)
                    const room = list.length > 4 ? 3 : 4
                    return (
                      <td
                        key={text}
                        onDragOver={(event) => { if (dragged.current) { event.preventDefault(); setOver(text) } }}
                        onDrop={(event) => { event.preventDefault(); drop(date) }}
                        className={cx('h-28 border border-line p-1 align-top', over === text ? 'bg-accent/10' : (date < month.first || date >= month.next) && 'bg-side')}
                      >
                        <time dateTime={text} aria-label={formatDay(date, { dateStyle: 'full' })} className={cx('mb-0.5 inline-flex size-6 items-center justify-center rounded-full text-xs tabular-nums', text === today ? 'bg-solid font-semibold text-white' : 'text-muted')}>{formatDay(date, { day: 'numeric' })}</time>
                        <div className="grid grid-cols-1 gap-0.5">
                          {list.slice(0, room).map((record) => entry(record, date))}
                          {list.length > room && (
                            <Popover look="quiet" className="min-h-6! justify-start! px-1.5! py-0! text-xs" label={t('{count} more on {day}', { count: formatNumber(list.length - room), day: formatDay(date, { dateStyle: 'long' }) })} button={t('{count} more', { count: formatNumber(list.length - room) })}>
                              {() => <div className="grid max-h-80 w-64 grid-cols-1 gap-1 overflow-y-auto p-2">{list.map((record) => entry(record, date))}</div>}
                            </Popover>
                          )}
                        </div>
                      </td>
                    )
                  })}
                </tr>
              ))}
            </tbody>
          </table>
          {/* Seven columns do not fit on a phone, so there the days with something on them follow each other. */}
          <ol className="grid gap-4 md:hidden">
            {busy.map((date) => (
              <li key={+date}>
                <h3 className="mb-1 text-xs font-medium text-muted">{formatDay(date, { weekday: 'long', day: 'numeric', month: 'long' })}</h3>
                <ul className="grid gap-2">{on(date).map((record) => <li key={record.key} className={cx('flex rounded-lg border border-line bg-surface', toneClass(record))}><Card dense record={record} columns={columns} schema={schema} opens={opens} menu={menuFor(record)} /></li>)}</ul>
              </li>
            ))}
            {busy.length === 0 && <li className="text-muted">{t('Nothing in this month.')}</li>}
          </ol>
        </div>
      )}
    </div>
  )
}

type TreeDrag = { record: RecordData; parent?: string }
type TreeShared = Common & { way: Way; dragged: { current?: TreeDrag }; move: ReturnType<typeof useMove>; isFlat: boolean }

/** Records below the record they belong to. A search shows everything it finds without the levels. */
export function Tree(props: Common & { way: Way; isFlat: boolean }) {
  const dragged = useRef<TreeDrag>(undefined)
  const move = useMove(props.source)
  return <div className="py-2"><TreeLevel {...props} dragged={dragged} move={move} above={[]} /></div>
}

function TreeLevel({ parent, above, ...shared }: TreeShared & { parent?: string; above: string[] }) {
  const { schema, source, state, isFlat } = shared
  const body = { ...toRequest(state, schema), groupBy: undefined, page: 1, pageSize: 200, part: isFlat ? undefined : { kind: 'tree', value: parent ?? null } }
  const { data, error, refetch } = useQuery({
    queryKey: ['list', source, body],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, body, signal),
    placeholderData: keepPreviousData,
  })
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  if (!data.rows.length) return parent ? null : <p className="p-12 text-center text-muted">{isFlat ? t('Nothing matches your search.') : schema.emptyText ?? t('There is nothing here yet.')}</p>
  return (
    <>
      <ul className={cx(parent !== undefined && 'ms-4 border-s border-line ps-2')}>
        {data.rows.map((record, index) => <TreeItem key={record.key} {...shared} record={record} parent={parent} above={above} index={index} count={data.rows.length} />)}
      </ul>
      {data.hasMore && <p className="px-3 py-2 text-muted">{t('Only the first {count} records are shown.', { count: formatNumber(data.rows.length) })}</p>}
    </>
  )
}

function TreeItem({ record, parent, above, index, count, ...shared }: TreeShared & { record: RecordData; parent?: string; above: string[]; index: number; count: number }) {
  const { schema, columns, opens, menuFor, way, dragged, move, isFlat } = shared
  const [isOpen, setIsOpen] = useState(above.length === 0)
  const [place, setPlace] = useState<'before' | 'in' | 'after'>()
  const isMovable = !isFlat && canMove(record) && (!!way.field || schema.ordered)
  const hasChildren = !isFlat && !!record.children
  const rest = columns.filter((column) => record.values[column.name] !== record.title && !pictures.includes(column.kind) && column.linksTo !== schema.name).slice(0, 3)

  const over = (event: DragEvent) => {
    const item = dragged.current
    if (!item || item.record.key === record.key || above.includes(item.record.key)) return
    const box = event.currentTarget.getBoundingClientRect()
    const part = (event.clientY - box.top) / box.height
    const canPlace = schema.ordered && (way.field || item.parent === parent)
    const next = canPlace && (part < 0.3 || !way.field) && part < 0.5 ? 'before' : canPlace && (part > 0.7 || !way.field) ? 'after' : way.field ? 'in' : undefined
    if (!next) return
    event.preventDefault()
    setPlace(next)
  }
  const drop = (event: DragEvent) => {
    event.preventDefault()
    const item = dragged.current
    const target = place
    setPlace(undefined)
    if (!item || !target) return
    if (target === 'in') {
      if (item.parent !== record.key) void move.save(item.record, { [way.field!]: record.key })
      setIsOpen(true)
    } else {
      void move.order(item.record, { [target]: record.key }, item.parent === parent ? undefined : { [way.field!]: parent ?? null })
    }
  }
  const menu: MenuEntry[] = [
    ...menuFor(record),
    ...(isMovable && schema.ordered && index > 0 ? [{ label: t('Move up'), icon: 'arrow-up', run: () => void move.order(record, { step: -1 }) }] : []),
    ...(isMovable && schema.ordered && index < count - 1 ? [{ label: t('Move down'), icon: 'arrow-down', run: () => void move.order(record, { step: 1 }) }] : []),
  ]
  return (
    <li>
      <div
        onDragOver={over}
        onDragLeave={() => setPlace(undefined)}
        onDrop={drop}
        className={cx('flex min-h-11 items-center gap-2 rounded-lg px-1 hover:bg-hover', place === 'in' && 'bg-accent/10 outline-2 outline-accent', place === 'before' && 'shadow-[0_-2px_var(--kv-accent)]', place === 'after' && 'shadow-[0_2px_var(--kv-accent)]', move.moving === record.key && 'opacity-50', toneClass(record))}
      >
        {isMovable && (
          <span
            draggable
            aria-hidden
            title={t('Drag to move')}
            onDragStart={(event) => { dragged.current = { record, parent }; event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', record.title) }}
            onDragEnd={() => { dragged.current = undefined; setPlace(undefined) }}
            className="flex size-6 shrink-0 cursor-grab items-center justify-center text-muted"
          >
            <GripVertical className="size-4" />
          </span>
        )}
        {hasChildren
          ? <button type="button" aria-expanded={isOpen} aria-label={t('Records below {name}', { name: record.title })} onClick={() => setIsOpen(!isOpen)} className="flex size-6 shrink-0 items-center justify-center rounded text-muted hover:text-ink"><ChevronRight aria-hidden className={cx('size-4 transition-transform', isOpen ? 'rotate-90' : 'rtl:rotate-180')} /></button>
          : !isFlat && <span className="size-6 shrink-0" />}
        <Title record={record} opens={opens} className="min-w-0 truncate" />
        {hasChildren && <span className="text-xs text-muted tabular-nums">{formatNumber(record.children!)}</span>}
        <span className="ms-auto hidden min-w-0 items-center gap-6 sm:flex">
          {rest.map((column) => <span key={column.name} className="flex min-w-0 items-baseline gap-1.5"><span className="shrink-0 text-xs text-muted">{column.label}</span><span className="min-w-0 truncate"><Cell column={column} record={record} /></span></span>)}
        </span>
        <span className="ms-auto shrink-0 sm:ms-0"><ActionMenu label={t('Tools for {name}', { name: record.title })} entries={menu} /></span>
      </div>
      {hasChildren && isOpen && <TreeLevel {...shared} parent={record.key} above={[...above, record.key]} />}
    </li>
  )
}
