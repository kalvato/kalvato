import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ArrowDown, ArrowUp, ArrowUpDown, ChevronLeft, ChevronRight, Columns3, Search, X } from 'lucide-react'
import { Fragment, useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { request, type Column, type ListData, type RecordData, type Schema } from '../api'
import { formatNumber, formatValue, isNumeric } from '../lib/format'
import { isPlainClick, Link, navigate, recordPath } from '../lib/router'
import { useStored } from '../lib/store'
import { cx, t } from '../lib/text'
import { Cell } from '../ui/Cell'
import { Button, Failure, Loading, Popover, Select, useDelayed } from '../ui/parts'
import { FilterBar } from './Filters'
import { isFiltered, toRequest, type ListState } from './state'

/** A list with search, filters, sorting, grouping, totals and pages. */
export function List({ schema, source, state, change, heading, opens }: {
  schema: Schema
  /** The address of the list on the server. */
  source: string
  state: ListState
  change: (change: Partial<ListState>) => void
  heading?: ReactNode
  /** The resource whose page a row opens. */
  opens?: string
}) {
  const { data, error, isPlaceholderData, refetch } = useQuery({
    queryKey: ['list', source, toRequest(state, schema)],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, toRequest(state, schema), signal),
    placeholderData: keepPreviousData,
  })
  const [chosen, setChosen] = useStored<Record<string, boolean>>(`columns:${source.replace(/\/records\/[^/]+/, '')}`, {})
  const columns = schema.columns.filter((column) => chosen[column.name] ?? !column.hidden)
  const canSearch = schema.columns.some((column) => column.searchable)

  const filters = <FilterBar schema={schema} source={source} state={state} change={change} />

  return (
    <section className="flex min-w-0 flex-col gap-4">
      {heading}
      <div className="flex flex-wrap items-center gap-2">
        {canSearch ? <SearchBox value={state.search} onChange={(search) => change({ search })} /> : filters}
        <div className="ms-auto flex gap-2">
          {schema.groups.length > 0 && (
            <Select label={t('Group by')} value={state.groupBy ?? ''} onChange={(group) => change({ groupBy: group || undefined })}>
              <option value="">{t('No groups')}</option>
              {schema.groups.map((group) => <option key={group.value} value={String(group.value)}>{t('By {name}', { name: group.label })}</option>)}
            </Select>
          )}
          <Popover square align="end" label={t('Choose columns')} button={<Columns3 aria-hidden className="size-4" />}>
            {() => (
              <fieldset className="flex flex-col p-2">
                <legend className="sr-only">{t('Choose columns')}</legend>
                {schema.columns.map((column) => (
                  <label key={column.name} className="flex min-h-8 cursor-pointer items-center gap-2 rounded-md px-2 hover:bg-hover">
                    <input
                      type="checkbox"
                      className="size-4 accent-solid"
                      checked={columns.includes(column)}
                      disabled={columns.length === 1 && columns[0] === column}
                      onChange={(event) => setChosen({ ...chosen, [column.name]: event.target.checked })}
                    />
                    {column.label}
                  </label>
                ))}
              </fieldset>
            )}
          </Popover>
        </div>
      </div>
      {canSearch && filters}
      <div className="overflow-hidden rounded-xl border border-line bg-surface">
        {error ? <Failure error={error} retry={refetch} />
          : !data ? <Loading />
          : data.rows.length === 0 ? (
            <div className="flex flex-col items-center gap-4 p-12 text-center text-muted">
              <p>{isFiltered(state) ? t('Nothing matches your search.') : schema.emptyText ?? t('There is nothing here yet.')}</p>
              {isFiltered(state) && <Button onClick={() => change({ search: '', filters: {}, where: undefined })}>{t('Show everything')}</Button>}
            </div>
          ) : (
            <div className={cx('transition-opacity', isPlaceholderData && 'opacity-60')}>
              <Table schema={schema} columns={columns} data={data} state={state} change={change} opens={opens} />
            </div>
          )}
        {data && data.rows.length > 0 && <Pager data={data} state={state} size={state.pageSize ?? schema.pageSize} change={change} />}
      </div>
    </section>
  )
}

function SearchBox({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const [text, setText] = useState(value)
  const input = useRef<HTMLInputElement>(null)
  const sent = useRef(value)
  const delayed = useDelayed(text)

  useEffect(() => {
    if (delayed === sent.current) return
    sent.current = delayed
    onChange(delayed)
  }, [delayed, onChange])

  // The address changed in another way, for example with the back button.
  useEffect(() => {
    if (value !== sent.current) {
      sent.current = value
      setText(value)
    }
  }, [value])

  return (
    <div className="relative w-full max-w-sm">
      <Search aria-hidden className="pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2 text-muted" />
      <input
        ref={input}
        type="text"
        role="searchbox"
        data-search
        aria-label={t('Search')}
        placeholder={t('Search')}
        value={text}
        onChange={(event) => setText(event.target.value)}
        className="field px-9"
      />
      {text && (
        <button type="button" aria-label={t('Clear search')} onClick={() => { setText(''); input.current?.focus() }} className="absolute end-1.5 top-1/2 flex size-6 -translate-y-1/2 items-center justify-center rounded text-muted hover:text-ink">
          <X aria-hidden className="size-4" />
        </button>
      )}
    </div>
  )
}

function Table({ schema, columns, data, state, change, opens }: {
  schema: Schema
  columns: Column[]
  data: ListData
  state: ListState
  change: (change: Partial<ListState>) => void
  opens?: string
}) {
  const body = useRef<HTMLTableSectionElement>(null)
  const sort = state.sort ?? schema.defaultSort
  const hasTotals = columns.some((column) => data.totals[column.name])
  const group = state.groupBy ? schema.columns.find((column) => column.name === state.groupBy) : undefined
  // The first column leads to the record, unless it already leads somewhere else.
  const lead = columns.find((column) => !column.linksTo && column.kind !== 'link' && column.kind !== 'image' && column.kind !== 'boolean') ?? columns[0]

  const toggle = (column: Column) => {
    const current = sort.find((item) => item.path === column.name)
    change({ sort: !current ? [{ path: column.name }] : current.descending ? undefined : [{ path: column.name, descending: true }] })
  }

  const move = (event: KeyboardEvent) => {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return
    const links = [...body.current!.querySelectorAll<HTMLElement>('[data-lead]')]
    const next = links.indexOf(document.activeElement as HTMLElement) + (event.key === 'ArrowDown' ? 1 : -1)
    if (links[next]) {
      event.preventDefault()
      links[next].focus()
    }
  }

  return (
    <div className="overflow-x-auto">
      <table className="w-full border-collapse text-start">
        <thead>
          <tr className="border-b border-line">
            {columns.map((column) => {
              const sorted = sort.find((item) => item.path === column.name)
              return (
                <th
                  key={column.name}
                  scope="col"
                  aria-sort={sorted ? (sorted.descending ? 'descending' : 'ascending') : undefined}
                  className={cx('px-4 py-2 text-xs font-medium whitespace-nowrap text-muted', isNumeric(column) ? 'text-end' : 'text-start')}
                >
                  {column.sortable ? (
                    <button type="button" onClick={() => toggle(column)} className={cx('group inline-flex min-h-6 items-center gap-1 rounded hover:text-ink', sorted && 'text-ink', isNumeric(column) && 'flex-row-reverse')}>
                      {column.label}
                      {sorted ? (sorted.descending ? <ArrowDown aria-hidden className="size-3.5" /> : <ArrowUp aria-hidden className="size-3.5" />)
                        : <ArrowUpDown aria-hidden className="size-3.5 opacity-0 group-hover:opacity-60 group-focus-visible:opacity-60" />}
                    </button>
                  ) : column.label}
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody ref={body} onKeyDown={move}>
          {data.rows.map((record, index) => (
            <Fragment key={record.key}>
              {state.groupBy && (index === 0 || String(data.rows[index - 1].group) !== String(record.group)) && (
                <tr className="border-b border-line bg-hover">
                  <th scope="colgroup" colSpan={columns.length} className="px-4 py-2 text-start font-medium">
                    {(group ? formatValue(record.group, group) : String(record.group ?? '')) || t('Empty')}
                  </th>
                </tr>
              )}
              <Row record={record} columns={columns} lead={lead} opens={opens} />
            </Fragment>
          ))}
        </tbody>
        {hasTotals && (
          <tfoot>
            <tr className="border-t border-line">
              {columns.map((column) => (
                <td key={column.name} className={cx('px-4 py-3 align-top tabular-nums', isNumeric(column) && 'text-end')}>
                  {Object.entries(data.totals[column.name] ?? {}).map(([name, value]) => (
                    <div key={name} className="whitespace-nowrap">
                      <span className="text-xs text-muted">{t(totals[name as keyof typeof totals])} </span>
                      <span className="font-medium">{name === 'count' ? formatNumber(value) : formatValue(value, name === 'average' && column.kind === 'number' ? { ...column, decimals: column.decimals ?? 2 } : column) || '0'}</span>
                    </div>
                  ))}
                </td>
              ))}
            </tr>
          </tfoot>
        )}
      </table>
    </div>
  )
}

const totals = { count: 'Count', sum: 'Sum', average: 'Average', min: 'Lowest', max: 'Highest' }

function Row({ record, columns, lead, opens }: { record: RecordData; columns: Column[]; lead: Column; opens?: string }) {
  const path = opens && recordPath(opens, record.key)
  return (
    <tr
      className={cx('border-b border-line last:border-b-0', path && 'cursor-pointer hover:bg-hover has-[[data-lead]:focus-visible]:bg-hover')}
      onClick={(event) => {
        // A click on a link, a button or selected text is not a click on the row.
        if (!path || !isPlainClick(event) || (event.target as Element).closest('a, button, input, label') || getSelection()?.toString()) return
        navigate(path)
      }}
    >
      {columns.map((column) => (
        <td key={column.name} className={cx('px-4 py-2.5 align-middle', column === lead && 'min-w-36', isNumeric(column) && 'text-end tabular-nums')}>
          {column === lead && path
            ? <Link to={path} data-lead className="rounded font-medium"><Cell column={column} record={record} /><span className="sr-only">{record.values[column.name] ? '' : record.title}</span></Link>
            : <Cell column={column} record={record} />}
        </td>
      ))}
    </tr>
  )
}

function Pager({ data, state, size, change }: { data: ListData; state: ListState; size: number; change: (change: Partial<ListState>) => void }) {
  const from = (state.page - 1) * size + 1
  const total = formatNumber(data.total.value, data.total.isExact ? {} : { notation: 'compact', maximumFractionDigits: 1 })
  return (
    <div className="flex flex-wrap items-center gap-x-4 gap-y-2 border-t border-line px-4 py-2 text-muted">
      <p role="status">
        {t(data.total.isExact ? '{from} to {to} of {total}' : '{from} to {to} of about {total}', {
          from: formatNumber(from), to: formatNumber(from + data.rows.length - 1), total,
        })}
      </p>
      <Select label={t('Rows on a page')} className="ms-auto" value={String(size)} onChange={(value) => change({ pageSize: Number(value) })}>
        {[...new Set([10, 25, 50, 100, size])].sort((a, b) => a - b).map((item) => <option key={item} value={item}>{t('{count} rows', { count: item })}</option>)}
      </Select>
      <nav aria-label={t('Pages')} className="flex gap-1">
        <Button square aria-label={t('Previous page')} disabled={state.page === 1} onClick={() => change({ page: state.page - 1 })}><ChevronLeft aria-hidden className="size-4 rtl:rotate-180" /></Button>
        <Button square aria-label={t('Next page')} disabled={!data.hasMore} onClick={() => change({ page: state.page + 1 })}><ChevronRight aria-hidden className="size-4 rtl:rotate-180" /></Button>
      </nav>
    </div>
  )
}
