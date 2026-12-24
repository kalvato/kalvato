import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowDown, ArrowUp, ArrowUpDown, ChevronLeft, ChevronRight, Columns3, GripVertical, History as HistoryIcon, Link2, Plus, Search, Trash2, X } from 'lucide-react'
import { Fragment, lazy, Suspense, useEffect, useRef, useState, type DragEvent, type KeyboardEvent, type ReactNode } from 'react'
import { ActionMenu, type MenuEntry } from '../actions/Menu'
import { actionsFor, refresh, standard, useActions, type Selection } from '../actions/useActions'
import { request, type Column, type Job, type ListData, type RecordData, type Schema } from '../api'
import { formatNumber, formatValue, isNumeric } from '../lib/format'
import { FormDialog } from '../form/RecordForm'
import { editPath, isPlainClick, Link, navigate, recordPath } from '../lib/router'
import { follow } from '../lib/jobs'
import { useCommands, useStart } from '../lib/commands'
import { useStored } from '../lib/store'
import { cx, inside, t } from '../lib/text'
import { Cell, FileSource } from '../ui/Cell'
import { Picker } from '../ui/Picker'
import { Button, Dialog, Failure, Icon, Loading, Popover, Select, useDelayed } from '../ui/parts'
import { toast } from '../ui/toast'
import { FilterBar } from './Filters'
import { canEditInline, InlineEdit } from './InlineEdit'
import { Slot } from '../plugins'
import { Views } from './Views'
import { isFiltered, toRequest, type ListState } from './state'
import { Board, Calendar, Cards, ListTabs, Tree, useOrderOf, WayPicker } from './ways'

const ImportDialog = lazy(() => import('./ImportDialog'))
const History = lazy(() => import('../record/History'))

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
  // Deleted records are only shown in the table.
  const wanted = state.trashed ? 'table' : state.view ?? schema.firstView
  const way = schema.views.find((item) => item.kind === wanted)
  const kind = way?.kind ?? 'table'
  const isPaged = kind === 'table' || kind === 'cards'
  const { data, error, isPlaceholderData, refetch } = useQuery({
    queryKey: ['list', source, toRequest(state, schema)],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, toRequest(state, schema), signal),
    placeholderData: keepPreviousData,
    enabled: isPaged,
  })
  const [chosen, setChosen] = useStored<Record<string, boolean>>(`columns:${source.replace(/\/records\/[^/]+/, '')}`, {})
  const columns = schema.columns.filter((column) => chosen[column.name] ?? !column.hidden)
  const client = useQueryClient()
  const [picked, setPicked] = useState<{ keys: string[]; all: boolean }>(nothing)
  const [form, setForm] = useState<{ id?: string; copyOf?: string; title: string }>()
  const [isImporting, setIsImporting] = useState(false)
  const [isAttaching, setIsAttaching] = useState(false)
  const [seesHistory, setSeesHistory] = useState(false)
  const { page: _, pageSize: __, sort: ___, groupBy: ____, ...scope } = toRequest(state, schema)
  const scopeText = JSON.stringify(scope)
  // Records that the new search hides must not stay picked.
  useEffect(() => setPicked(nothing), [scopeText, kind])
  const actions = useActions(source, () => setPicked(nothing))

  const can = (ability: Schema['abilities'][number]) => schema.abilities.includes(ability)
  const seesDeleted = schema.keepsDeleted && (can('restore') || can('forceDelete'))
  const bulk = [
    ...(state.trashed ? [] : schema.actions.filter((action) => action.places.includes('bulk'))),
    ...(state.trashed
      ? [...(can('restore') ? [standard.restore] : []), ...(can('forceDelete') ? [standard.forceDelete] : [])]
      : [...(schema.attach ? [standard.detach] : []), ...(can('delete') ? [schema.keepsDeleted ? standard.trash : standard.delete] : [])]),
  ]
  const selection: Selection = picked.all ? { all: toRequest(state, schema), count: data?.total.value ?? 0 } : { keys: picked.keys, count: picked.keys.length }
  const title = t('New {name}', { name: inside(schema.label) })
  // A linked record has no page of its own here, so its form opens beside the list.
  const isPanel = schema.editInPanel || !opens
  const add = (copyOf?: string) => (isPanel ? setForm({ title, copyOf }) : navigate(`${schema.name}/new${copyOf ? `?copy=${encodeURIComponent(copyOf)}` : ''}`))
  const menuFor = (record: RecordData): MenuEntry[] => [
    ...(record.abilities.includes('update') ? [{ label: t('Edit'), icon: 'pencil', run: () => (isPanel ? setForm({ id: record.key, title: t('Edit {name}', { name: record.title }) }) : navigate(editPath(schema.name, record.key))) }] : []),
    ...(schema.duplicate && can('create') && !state.trashed ? [{ label: t('Duplicate'), icon: 'copy', run: () => add(record.key) }] : []),
    ...actionsFor(schema, record, 'row').map((action) => ({ label: action.label, icon: action.icon, danger: action.tone === 'danger', run: () => actions.run(action, { keys: [record.key], count: 1 }) })),
  ]
  const save = async (format: 'csv' | 'excel', keys?: string[]) => {
    try {
      follow(await request<Job>('POST', `${source}/export`, {
        format, keys, list: toRequest(state, schema), columns: columns.map((column) => column.name), timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
      }))
    } catch (problem) {
      toast((problem as Error).message, 'danger')
    }
  }
  const files: MenuEntry[] = [
    ...(can('import') && !state.trashed ? [{ label: t('Import from CSV'), icon: 'file-up', run: () => setIsImporting(true) }] : []),
    ...(can('export') ? [
      { label: t('Export to CSV'), icon: 'file-down', run: () => void save('csv') },
      { label: t('Export to Excel'), icon: 'file-spreadsheet', run: () => void save('excel') },
    ] : []),
  ]
  const buttons = !state.trashed && (
    <>
      {schema.actions.filter((action) => action.places.includes('list')).map((action) => (
        <Button key={action.name} onClick={() => actions.run(action, { count: 0 })}>{action.icon && <Icon name={action.icon} />}{action.label}</Button>
      ))}
      {schema.attach && <Button onClick={() => setIsAttaching(true)}><Link2 aria-hidden className="size-4" />{t('Attach')}</Button>}
      {can('create') && <Button look={heading ? 'primary' : 'plain'} onClick={() => add()}><Plus aria-hidden className="size-4" />{title}</Button>}
    </>
  )
  // A list inside the page of a record keeps the keys free for that record.
  useCommands([
    ...(can('create') && !state.trashed ? [{ label: title, icon: 'plus', key: 'n', run: () => add() }] : []),
    ...(state.trashed ? [] : schema.actions.filter((action) => action.places.includes('list')).map((action) => ({ label: action.label, icon: action.icon, run: () => actions.run(action, { count: 0 }) }))),
    ...(can('history') ? [{ label: t('History'), icon: 'history', key: 'h', run: () => setSeesHistory(true) }] : []),
    ...files,
  ], !!heading)
  useStart(schema.name, (name) => {
    const action = schema.actions.find((item) => item.name === name)
    if (action) actions.run(action, { count: 0 })
  }, !!heading)
  const canSearch = schema.columns.some((column) => column.searchable)

  const canPick = bulk.length > 0 || can('export')
  const shared = { schema, source, state, columns, opens, menuFor }

  const filters = <FilterBar schema={schema} source={source} state={state} change={change} />

  return (
    <section className="flex min-w-0 flex-col gap-4">
      {heading && <div className="flex flex-wrap items-center gap-x-6 gap-y-3">{heading}<div className="ms-auto flex flex-wrap gap-2">{buttons}</div></div>}
      {opens && <Slot name="list.top" resource={schema.name} />}
      {schema.tabs.length > 0 && !state.trashed && <ListTabs schema={schema} source={source} value={state.tab} onChange={(tab) => change({ tab })} />}
      <div className="flex flex-wrap items-center gap-2">
        {canSearch && <SearchBox value={state.search} onChange={(search) => change({ search })} />}
        {filters}
        <div className="ms-auto flex flex-wrap gap-2">
          {!heading && buttons}
          {seesDeleted && (
            <Button square aria-label={t('Deleted records')} title={t('Deleted records')} aria-pressed={!!state.trashed} look={state.trashed ? 'primary' : 'plain'} onClick={() => change({ trashed: state.trashed ? undefined : true })}>
              <Trash2 aria-hidden className="size-4" />
            </Button>
          )}
          {heading && can('history') && (
            <Button square aria-label={t('History')} title={t('History')} onClick={() => setSeesHistory(true)}><HistoryIcon aria-hidden className="size-4" /></Button>
          )}
          {schema.views.length > 0 && !state.trashed && <WayPicker ways={['table', ...schema.views.map((item) => item.kind)]} value={kind} onChange={(next) => change({ view: next === schema.firstView ? undefined : next })} />}
          {schema.groups.length > 0 && kind === 'table' && (
            <Select label={t('Group by')} value={state.groupBy ?? ''} onChange={(group) => change({ groupBy: group || undefined })}>
              <option value="">{t('No groups')}</option>
              {schema.groups.map((group) => <option key={group.value} value={String(group.value)}>{t('By {name}', { name: group.label })}</option>)}
            </Select>
          )}
          {heading && <Views schema={schema} state={state} change={change} />}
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
          <ActionMenu label={t('Import and export')} entries={files} />
        </div>
      </div>
      {state.trashed && <p className="text-muted">{t('These records are deleted. You can restore them.')}</p>}
      {(picked.all || picked.keys.length > 0) && (
        <div role="region" aria-label={t('Picked records')} className="flex flex-wrap items-center gap-2 rounded-xl bg-accent/8 px-3 py-1.5">
          <p role="status" className="me-2 font-medium">{t('{count} picked', { count: formatNumber(selection.count) })}</p>
          {!picked.all && data && data.total.value > picked.keys.length && picked.keys.length >= data.rows.length && (
            <Button look="quiet" onClick={() => setPicked({ keys: [], all: true })}>{t('Pick all {count}', { count: formatNumber(data.total.value) })}</Button>
          )}
          <div className="ms-auto flex flex-wrap gap-2">
            {bulk.map((action) => (
              <Button key={action.name} onClick={() => actions.run(action, selection)} className={action.tone === 'danger' ? 'text-danger' : ''}>{action.icon && <Icon name={action.icon} />}{action.label}</Button>
            ))}
            {can('export') && (
              <ActionMenu
                label={t('Export')}
                button={<><Icon name="file-down" />{t('Export')}</>}
                entries={[
                  { label: 'CSV', icon: 'file-down', run: () => void save('csv', picked.all ? undefined : picked.keys) },
                  { label: 'Excel', icon: 'file-spreadsheet', run: () => void save('excel', picked.all ? undefined : picked.keys) },
                ]}
              />
            )}
            <Button look="quiet" onClick={() => setPicked(nothing)}>{t('Clear')}</Button>
          </div>
        </div>
      )}
      <FileSource value={source}>
      <div className="border-t border-line">
        {kind === 'board' ? <Board {...shared} way={way!} />
          : kind === 'calendar' ? <Calendar {...shared} way={way!} change={change} />
          : kind === 'tree' ? <Tree {...shared} way={way!} isFlat={isFiltered(state)} />
          : error ? <Failure error={error} retry={refetch} />
          : !data ? <Loading />
          : data.rows.length === 0 ? (
            <div className="flex flex-col items-center gap-4 p-12 text-center text-muted">
              <p>{isFiltered(state) ? t('Nothing matches your search.') : schema.emptyText ?? t('There is nothing here yet.')}</p>
              {isFiltered(state) && <Button onClick={() => change({ search: '', filters: {}, where: undefined })}>{t('Show everything')}</Button>}
            </div>
          ) : (
            <div className={cx('transition-opacity', isPlaceholderData && 'opacity-60')}>
              {kind === 'cards' ? <Cards {...shared} data={data} picked={canPick ? (key) => picked.all || picked.keys.includes(key) : undefined} onPick={(key, on) => setPicked({ keys: on ? [...picked.keys, key] : (picked.all ? data.rows.map((row) => row.key) : picked.keys).filter((item) => item !== key), all: false })} /> : <Table schema={schema} columns={columns} data={data} state={state} change={change} opens={opens} source={source} menuFor={menuFor} picked={canPick ? picked : undefined} setPicked={setPicked} />}
            </div>
          )}
        {isPaged && data && data.rows.length > 0 && <Pager data={data} state={state} size={state.pageSize ?? schema.pageSize} change={change} />}
      </div>
      </FileSource>
      {actions.dialog}
      {isImporting && <Suspense><ImportDialog schema={schema} source={source} onClose={() => setIsImporting(false)} /></Suspense>}
      {seesHistory && <Suspense><History schema={schema} source={source} title={t('History of {name}', { name: inside(schema.pluralLabel) })} onClose={() => setSeesHistory(false)} /></Suspense>}
      {isAttaching && <AttachDialog source={source} label={schema.pluralLabel} onClose={() => setIsAttaching(false)} />}
      {form && (
        <FormDialog
          side
          title={form.title}
          target={{ source, id: form.id, copyOf: form.copyOf }}
          submit={form.id ? t('Save') : t('Create')}
          onClose={() => setForm(undefined)}
          send={async (body) => {
            await request(form.id ? 'PUT' : 'POST', `${source}/records${form.id ? `/${encodeURIComponent(form.id)}` : ''}`, body)
            toast(form.id ? t('Saved.') : t('{name} added.', { name: schema.label }))
            setForm(undefined)
            await refresh(client)
          }}
        />
      )}
    </section>
  )
}

type Picked = { keys: string[]; all: boolean }
const nothing: Picked = { keys: [], all: false }

/** Links records that already exist. */
function AttachDialog({ source, label, onClose }: { source: string; label: string; onClose: () => void }) {
  const client = useQueryClient()
  const [keys, setKeys] = useState<string[]>([])
  const [busy, setBusy] = useState(false)
  const attach = async () => {
    setBusy(true)
    try {
      await request('POST', `${source}/attach`, { keys })
      onClose()
      await refresh(client)
    } catch (error) {
      toast((error as Error).message, 'danger')
      setBusy(false)
    }
  }
  return (
    <Dialog
      title={t('Attach {name}', { name: inside(label) })}
      onClose={onClose}
      footer={<><Button look="quiet" onClick={onClose}>{t('Cancel')}</Button><Button look="primary" busy={busy} disabled={!keys.length} onClick={() => void attach()}>{t('Attach')}</Button></>}
    >
      <Picker autoFocus multiple label={label} source={`${source}/attach/options`} value={keys} onChange={setKeys} />
    </Dialog>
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
    <div className="relative w-full sm:w-64">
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
        onKeyDown={(event) => {
          if (event.key !== 'ArrowDown') return
          event.preventDefault()
          event.currentTarget.closest('section')?.querySelector<HTMLElement>('[data-lead]')?.focus()
        }}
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

const notLeading: Column['kind'][] = ['image', 'boolean', 'avatar', 'images', 'files', 'progress', 'rating', 'blocks', 'tags', 'color', 'icon']

function Table({ schema, columns, data, state, change, opens, source, menuFor, picked, setPicked }: {
  schema: Schema
  columns: Column[]
  data: ListData
  state: ListState
  change: (change: Partial<ListState>) => void
  opens?: string
  source: string
  menuFor: (record: RecordData) => MenuEntry[]
  /** Leave out when there is nothing to do with several records. */
  picked?: Picked
  setPicked: (picked: Picked) => void
}) {
  const body = useRef<HTMLTableSectionElement>(null)
  const sort = state.sort ?? schema.defaultSort
  const hasTotals = columns.some((column) => data.totals[column.name])
  const group = state.groupBy ? schema.columns.find((column) => column.name === state.groupBy) : undefined
  // The first column leads to the record, unless it already leads somewhere else.
  const lead = columns.find((column) => !column.linksTo && column.kind !== 'link' && !notLeading.includes(column.kind)) ?? columns[0]

  const keys = data.rows.map((row) => row.key)
  const isPicked = (key: string) => !!picked && (picked.all || picked.keys.includes(key))
  const pick = (list: string[], on: boolean) => {
    // Leaving one out of everything keeps the rest of this page.
    const old = picked!.all ? keys : picked!.keys
    setPicked({ keys: on ? [...new Set([...old, ...list])] : old.filter((key) => !list.includes(key)), all: false })
  }
  const count = keys.filter(isPicked).length
  // Dragging only makes sense while the list shows its own order.
  const order = useOrderOf(source)
  const isOrdered = schema.ordered && !state.sort && !state.groupBy && !state.trashed && !isFiltered(state) && !schema.views.some((item) => item.kind === 'tree')
  const dragged = useRef<RecordData>(undefined)
  const [over, setOver] = useState<number>()
  const menus = data.rows.map((record) => [
    ...menuFor(record),
    ...(isOrdered && record.abilities.includes('update') ? [
      { label: t('Move up'), icon: 'arrow-up', run: () => void order.order(record, { step: -1 }) },
      { label: t('Move down'), icon: 'arrow-down', run: () => void order.order(record, { step: 1 }) },
    ] : []),
  ])
  const hasMenu = menus.some((menu) => menu.length > 0)
  const width = columns.length + (picked ? 1 : 0) + (hasMenu ? 1 : 0) + (isOrdered ? 1 : 0)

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
    <div className="relative overflow-x-auto">
      <table className="w-full border-collapse text-start">
        <thead>
          {columns.some((column) => column.heading) && (
            <tr className="border-b border-line">
              {isOrdered && <td />}
              {picked && <td />}
              {headings(columns).map((heading, index) => heading.text
                ? <th key={index} scope="colgroup" colSpan={heading.count} className="border-s border-line px-3 pt-2 pb-1 text-start text-xs font-semibold first:border-s-0">{heading.text}</th>
                : <td key={index} colSpan={heading.count} />)}
              {hasMenu && <td />}
            </tr>
          )}
          <tr className="border-b border-line">
            {isOrdered && <td className="w-0" />}
            {picked && (
              <th scope="col" className="w-0 ps-3">
                <input
                  type="checkbox"
                  aria-label={t('Pick every row on this page')}
                  className="block size-4 accent-solid"
                  checked={count === keys.length}
                  ref={(box) => { if (box) box.indeterminate = count > 0 && count < keys.length }}
                  onChange={(event) => pick(keys, event.target.checked)}
                />
              </th>
            )}
            {columns.map((column) => {
              const sorted = sort.find((item) => item.path === column.name)
              return (
                <th
                  key={column.name}
                  scope="col"
                  aria-sort={sorted ? (sorted.descending ? 'descending' : 'ascending') : undefined}
                  className={cx('px-3 py-2 text-xs font-medium whitespace-nowrap text-muted', isNumeric(column) ? 'text-end' : 'text-start')}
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
            {hasMenu && <th scope="col" className="w-0"><span className="sr-only">{t('Tools')}</span></th>}
          </tr>
        </thead>
        <tbody ref={body} onKeyDown={move}>
          {data.rows.map((record, index) => (
            <Fragment key={record.key}>
              {state.groupBy && (index === 0 || String(data.rows[index - 1].group) !== String(record.group)) && (
                <tr className="border-b border-line bg-hover">
                  <th scope="colgroup" colSpan={width} className="px-4 py-2 text-start font-medium">
                    {(group ? formatValue(record.group, group) : String(record.group ?? '')) || t('Empty')}
                  </th>
                </tr>
              )}
              <Row
                record={record}
                columns={columns}
                lead={lead}
                opens={opens}
                source={source}
                menu={hasMenu ? menus[index] : undefined}
                isPicked={picked && isPicked(record.key)}
                onPick={(on) => pick([record.key], on)}
                drag={isOrdered ? {
                  isOver: over === index,
                  isBusy: order.moving === record.key,
                  start: record.abilities.includes('update') ? () => { dragged.current = record } : undefined,
                  end: () => { dragged.current = undefined; setOver(undefined) },
                  over: (event) => { if (dragged.current) { event.preventDefault(); setOver(index) } },
                  drop: (event) => {
                    const item = dragged.current
                    event.preventDefault()
                    setOver(undefined)
                    if (item && item !== record) void order.order(item, keys.indexOf(item.key) < index ? { after: record.key } : { before: record.key })
                  },
                } : undefined}
              />
            </Fragment>
          ))}
        </tbody>
        {hasTotals && (
          <tfoot>
            <tr className="border-t border-line">
              {isOrdered && <td />}
              {picked && <td />}
              {columns.map((column) => (
                <td key={column.name} className={cx('px-3 py-3 align-top tabular-nums', isNumeric(column) && 'text-end')}>
                  {Object.entries(data.totals[column.name] ?? {}).map(([name, value]) => (
                    <div key={name} className="whitespace-nowrap">
                      <span className="text-xs text-muted">{t(totals[name as keyof typeof totals])} </span>
                      <span className="font-medium">{name === 'count' ? formatNumber(value) : formatValue(value, name === 'average' && column.kind === 'number' ? { ...column, decimals: column.decimals ?? 2 } : column) || '0'}</span>
                    </div>
                  ))}
                </td>
              ))}
              {hasMenu && <td />}
            </tr>
          </tfoot>
        )}
      </table>
    </div>
  )
}

/** Neighbors with the same heading share one cell. */
const headings = (columns: Column[]) => columns.reduce<{ text?: string; count: number }[]>((list, column) => {
  const last = list[list.length - 1]
  if (last && last.text === column.heading) last.count++
  else list.push({ text: column.heading, count: 1 })
  return list
}, [])

const totals = { count: 'Count', sum: 'Sum', average: 'Average', min: 'Lowest', max: 'Highest' } // texts

type RowDrag = { isOver: boolean; isBusy: boolean; start?: () => void; end: () => void; over: (event: DragEvent) => void; drop: (event: DragEvent) => void }

function Row({ record, columns, lead, opens, source, menu, isPicked, onPick, drag }: {
  record: RecordData
  columns: Column[]
  lead: Column
  opens?: string
  source: string
  menu?: MenuEntry[]
  isPicked?: boolean
  onPick: (on: boolean) => void
  drag?: RowDrag
}) {
  const path = opens && recordPath(opens, record.key)
  const keys = useStored('keys', 'on')[0] === 'on'
  return (
    <tr
      className={cx('border-b border-line last:border-b-0', record.tone && record.tone !== 'neutral' && `tone-${record.tone} bg-(--tone)/8 shadow-[inset_3px_0_var(--tone)] rtl:shadow-[inset_-3px_0_var(--tone)]`, isPicked && 'bg-accent/5', drag?.isOver && 'bg-accent/10', drag?.isBusy && 'opacity-50', path && 'cursor-pointer hover:bg-hover has-[[data-lead]:focus-visible]:bg-hover')}
      onDragOver={drag?.over}
      onDrop={drag?.drop}
      onKeyDown={(event) => {
        if (event.key !== 'e' || !keys || event.ctrlKey || event.metaKey || event.altKey || !(event.target as Element).matches('[data-lead]')) return
        const edit = record.abilities.includes('update') && menu?.[0]
        if (!edit) return
        event.preventDefault()
        edit.run()
      }}
      onClick={(event) => {
        // A click on a link, a button or selected text is not a click on the row.
        if (!path || !isPlainClick(event) || (event.target as Element).closest('a, button, input, select, label, [popover], dialog') || getSelection()?.toString()) return
        navigate(path)
      }}
    >
      {drag && (
        <td className="w-0 ps-1">
          {drag.start && (
            <span
              draggable
              aria-hidden
              title={t('Drag to move')}
              onDragStart={(event) => { drag.start!(); event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', record.title) }}
              onDragEnd={drag.end}
              className="flex size-6 cursor-grab items-center justify-center text-muted"
            >
              <GripVertical className="size-4" />
            </span>
          )}
        </td>
      )}
      {isPicked !== undefined && (
        <td className="ps-3">
          <input type="checkbox" aria-label={t('Pick {name}', { name: record.title })} className="block size-4 accent-solid" checked={isPicked} onChange={(event) => onPick(event.target.checked)} />
        </td>
      )}
      {columns.map((column) => (
        <td key={column.name} className={cx('px-3 py-(--kv-row) align-middle', column === lead && 'min-w-36', isNumeric(column) && 'text-end tabular-nums')}>
          {column === lead && path
            ? <Link to={path} data-lead className="rounded font-medium"><Cell column={column} record={record} /><span className="sr-only">{record.values[column.name] ? '' : record.title}</span></Link>
            : canEditInline(column, record) ? <InlineEdit column={column} record={record} source={source} />
            : <Cell column={column} record={record} />}
        </td>
      ))}
      {menu && <td className="py-(--kv-row) pe-2 leading-none text-end"><ActionMenu label={t('Tools for {name}', { name: record.title })} entries={menu} /></td>}
    </tr>
  )
}

function Pager({ data, state, size, change }: { data: ListData; state: ListState; size: number; change: (change: Partial<ListState>) => void }) {
  const from = (state.page - 1) * size + 1
  const total = formatNumber(data.total.value, data.total.isExact ? {} : { notation: 'compact', maximumFractionDigits: 1 })
  return (
    <div className="flex flex-wrap items-center gap-x-4 gap-y-2 border-t border-line px-3 py-2 text-muted">
      <p role="status">
        {t(data.total.isExact ? '{from} to {to} of {total}' : '{from} to {to} of about {total}', {
          from: formatNumber(from), to: formatNumber(from + data.rows.length - 1), total,
        })}
      </p>
      <Select label={t('Rows on a page')} className="ms-auto" value={String(size)} onChange={(value) => change({ pageSize: Number(value) })}>
        {[...new Set([10, 25, 50, 100, size])].sort((a, b) => a - b).map((item) => <option key={item} value={item}>{t('{count} rows', { count: formatNumber(item) })}</option>)}
      </Select>
      <nav aria-label={t('Pages')} className="flex gap-1">
        <Button square aria-label={t('Previous page')} disabled={state.page === 1} onClick={() => change({ page: state.page - 1 })}><ChevronLeft aria-hidden className="size-4 rtl:rotate-180" /></Button>
        <Button square aria-label={t('Next page')} disabled={!data.hasMore} onClick={() => change({ page: state.page + 1 })}><ChevronRight aria-hidden className="size-4 rtl:rotate-180" /></Button>
      </nav>
    </div>
  )
}
