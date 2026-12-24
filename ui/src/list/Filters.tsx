import { Plus, Trash2, X } from 'lucide-react'
import { useId, useState } from 'react'
import type { Column, Condition, ConditionGroup, FilterInfo, Operator, Schema, Value } from '../api'
import { formatDate, formatNumber, formatValue } from '../lib/format'
import { cx, t } from '../lib/text'
import { Button, Dialog, Popover, Select } from '../ui/parts'
import { Picker, useNames } from '../ui/Picker'
import type { FilterValue, ListState, RangeValue } from './state'

type Set = (value: FilterValue | undefined) => void

const list = (value: FilterValue): string[] => (Array.isArray(value) ? value.map(String) : value === undefined || value === null ? [] : [String(value)])

/** One button for each filter. It shows the picked value and opens the control. */
export function FilterBar({ schema, source, state, change }: {
  schema: Schema
  source: string
  state: ListState
  change: (change: Partial<ListState>) => void
}) {
  const [isBuilding, setIsBuilding] = useState(false)
  const conditions = count(state.where)
  const set = (name: string, value: FilterValue | undefined) => {
    const filters = { ...state.filters }
    if (value === undefined || value === null || value === '' || (Array.isArray(value) && !value.length)) delete filters[name]
    else filters[name] = value
    change({ filters })
  }

  return (
    <div className="contents">
      {schema.filters.map((filter) => (
        <FilterButton key={filter.name} filter={filter} source={source} value={state.filters[filter.name]} set={(value) => set(filter.name, value)} />
      ))}
      <Button look={conditions ? 'plain' : 'quiet'} className={cx(conditions > 0 && 'border-accent text-accent')} onClick={() => setIsBuilding(true)}>
        {conditions ? t('Conditions: {count}', { count: conditions }) : <><Plus aria-hidden className="size-4" />{t('Condition')}</>}
      </Button>
      {(Object.keys(state.filters).length > 0 || conditions > 0) && (
        <Button look="quiet" onClick={() => change({ filters: {}, where: undefined })}>{t('Clear filters')}</Button>
      )}
      {isBuilding && (
        <Builder
          columns={filterable(schema)}
          value={state.where}
          onClose={() => setIsBuilding(false)}
          onApply={(where) => {
            change({ where })
            setIsBuilding(false)
          }}
        />
      )}
    </div>
  )
}

function FilterButton({ filter, source, value, set }: { filter: FilterInfo; source: string; value: FilterValue; set: Set }) {
  const options = filter.optionsFrom ? `${source}/options/${filter.optionsFrom}` : undefined
  const nameOf = useNames(options ?? '', options ? list(value) : [])
  const isSet = value !== undefined

  if (filter.kind === 'toggle') {
    return (
      <Button aria-pressed={value === true} onClick={() => set(value === true ? undefined : true)} className={cx(value === true && 'border-accent text-accent')}>
        {filter.label}
      </Button>
    )
  }

  const names = list(value).map((item) => filter.choices?.find((choice) => String(choice.value) === item)?.label ?? nameOf(item))
  const text = !isSet ? ''
    : filter.kind === 'boolean' ? (value ? t('Yes') : t('No'))
    : filter.kind === 'dateRange' ? range(value as RangeValue, formatDate)
    : filter.kind === 'numberRange' ? range(value as RangeValue, (item) => formatNumber(item, { maximumFractionDigits: 20 }))
    : names.length > 2 ? t('{first} and {count} more', { first: names[0], count: names.length - 1 }) : names.join(', ')

  return (
    <span className="inline-flex items-center">
      <Popover className={cx(isSet && 'rounded-e-none border-accent text-accent')} button={<span className="max-w-64 truncate">{filter.label}{isSet && `: ${text}`}</span>}>
        {(close) => <div className="p-3"><Control filter={filter} options={options} value={value} set={set} close={close} /></div>}
      </Popover>
      {isSet && (
        <button type="button" onClick={() => set(undefined)} aria-label={t('Clear {name}', { name: filter.label })} className="flex min-h-9 w-8 items-center justify-center rounded-e-lg border border-s-0 border-accent text-accent hover:bg-hover">
          <X aria-hidden className="size-4" />
        </button>
      )}
    </span>
  )
}

function range(value: RangeValue, format: (value: string) => string) {
  return value.from && value.to ? `${format(value.from)} – ${format(value.to)}`
    : value.from ? t('from {value}', { value: format(value.from) })
    : value.to ? t('up to {value}', { value: format(value.to) }) : ''
}

function Control({ filter, options, value, set, close }: { filter: FilterInfo; options?: string; value: FilterValue; set: Set; close: () => void }) {
  switch (filter.kind) {
    case 'select':
      return (
        <Picker
          label={filter.label}
          multiple
          autoFocus
          source={options}
          options={filter.choices?.map((choice) => ({ value: String(choice.value), label: choice.label }))}
          value={list(value)}
          onChange={set}
        />
      )
    case 'boolean':
      return (
        <div className="flex gap-2">
          {[true, false].map((item) => (
            <Button key={String(item)} aria-pressed={value === item} className={cx(value === item && 'border-accent text-accent')} onClick={() => { set(item); close() }}>
              {item ? t('Yes') : t('No')}
            </Button>
          ))}
        </div>
      )
    case 'text':
      return <TextControl label={filter.label} value={String(value ?? '')} apply={(text) => { set(text || undefined); close() }} />
    default:
      return <Range label={filter.label} isDate={filter.kind === 'dateRange'} value={(value as RangeValue) ?? {}} set={set} />
  }
}

function TextControl({ label, value, apply }: { label: string; value: string; apply: (value: string) => void }) {
  const [text, setText] = useState(value)
  return (
    <form className="flex gap-2" onSubmit={(event) => { event.preventDefault(); apply(text) }}>
      <input autoFocus aria-label={label} className="field" value={text} onChange={(event) => setText(event.target.value)} />
      <Button type="submit" look="primary">{t('Apply')}</Button>
    </form>
  )
}

function Range({ label, isDate, value, set }: { label: string; isDate: boolean; value: RangeValue; set: Set }) {
  const id = useId()
  const change = (part: RangeValue) => {
    const next = { ...value, ...part }
    if (!next.from) delete next.from
    if (!next.to) delete next.to
    set(next.from || next.to ? next : undefined)
  }
  return (
    <fieldset className="grid grid-cols-[auto_1fr] items-center gap-2">
      <legend className="sr-only">{label}</legend>
      {(['from', 'to'] as const).map((part) => (
        <div key={part} className="contents">
          <label htmlFor={id + part}>{part === 'from' ? t('From') : t('To')}</label>
          <input id={id + part} type={isDate ? 'date' : 'number'} step="any" className="field" value={value[part] ?? ''} onChange={(event) => change({ [part]: event.target.value })} />
        </div>
      ))}
    </fieldset>
  )
}

export const operators: Record<Operator, string> = {
  contains: 'contains', equal: 'is', notEqual: 'is not', startsWith: 'starts with', endsWith: 'ends with', // texts
  less: 'is less than', lessOrEqual: 'is at most', greater: 'is more than', greaterOrEqual: 'is at least', // texts
  in: 'is one of', isNull: 'is empty', isNotNull: 'is not empty', // texts
}

function operatorsFor(column: Column): Operator[] {
  if (column.choices || column.type === 'boolean') return column.choices ? ['equal', 'notEqual', 'in', 'isNull', 'isNotNull'] : ['equal', 'notEqual', 'isNull', 'isNotNull']
  if (column.type === 'text') return ['contains', 'equal', 'notEqual', 'in', 'startsWith', 'endsWith', 'isNull', 'isNotNull']
  return ['equal', 'notEqual', 'greater', 'greaterOrEqual', 'less', 'lessOrEqual', 'isNull', 'isNotNull']
}

const filterable = (schema: Schema) => schema.columns.filter((column) => column.type !== 'time' && column.kind !== 'json' && !column.computed)

export const count = (group: ConditionGroup | undefined): number =>
  group?.items.reduce((sum, item) => sum + ('items' in item ? count(item) : 1), 0) ?? 0

const first = (columns: Column[]): Condition => ({ path: columns[0].name, operator: operatorsFor(columns[0])[0], value: startValue(columns[0]) })

const startValue = (column: Column): Value => (column.choices ? column.choices[0]?.value : column.type === 'boolean' ? true : '')

/** Builds conditions of any depth, joined by "and" or "or". */
export function Builder({ columns, value, onApply, onClose }: { columns: Column[]; value?: ConditionGroup; onApply: (value: ConditionGroup | undefined) => void; onClose: () => void }) {
  const [group, setGroup] = useState<ConditionGroup>(value ?? { items: columns.length ? [first(columns)] : [] })
  const cleaned = clean(group)
  return (
    <Dialog
      wide
      title={t('Conditions')}
      onClose={onClose}
      footer={<>
        <Button onClick={onClose}>{t('Cancel')}</Button>
        <Button look="primary" onClick={() => onApply(cleaned.items.length ? cleaned : undefined)}>{t('Apply')}</Button>
      </>}
    >
      <Group columns={columns} value={group} onChange={setGroup} depth={0} />
    </Dialog>
  )
}

const needsValue = (operator: Operator) => operator !== 'isNull' && operator !== 'isNotNull'

/** Drops rows that are not filled in yet. */
function clean(group: ConditionGroup): ConditionGroup {
  const items = group.items
    .map((item) => ('items' in item ? clean(item) : Array.isArray(item.value) ? { ...item, value: item.value.map((part) => (typeof part === 'string' ? part.trim() : part)).filter((part) => part !== '') } : item))
    .filter((item) => ('items' in item ? item.items.length > 0 : !needsValue(item.operator) || (Array.isArray(item.value) ? item.value.length > 0 : item.value !== '' && item.value !== undefined)))
  return { ...group, items }
}

function Group({ columns, value, onChange, depth }: { columns: Column[]; value: ConditionGroup; onChange: (value: ConditionGroup) => void; depth: number }) {
  const replace = (index: number, item?: Condition) =>
    onChange({ ...value, items: item ? value.items.map((old, at) => (at === index ? item : old)) : value.items.filter((_, at) => at !== index) })
  return (
    <div className={cx('flex flex-col gap-3', depth > 0 && 'flex-1 rounded-lg border border-line p-3')}>
      <Select label={t('Join conditions')} className="w-56" value={value.any ? 'any' : 'all'} onChange={(text) => onChange({ ...value, any: text === 'any' })}>
        <option value="all">{t('All of these are true')}</option>
        <option value="any">{t('At least one is true')}</option>
      </Select>
      {value.items.map((item, index) => (
        <div key={index} className="flex items-start gap-2">
          {'items' in item
            ? <Group columns={columns} value={item} onChange={(next) => replace(index, next)} depth={depth + 1} />
            : <Row columns={columns} value={item} onChange={(next) => replace(index, next)} />}
          <Button look="quiet" square aria-label={t('Remove')} onClick={() => replace(index)}><Trash2 aria-hidden className="size-4" /></Button>
        </div>
      ))}
      <div className="flex gap-2">
        <Button look="quiet" onClick={() => onChange({ ...value, items: [...value.items, first(columns)] })}><Plus aria-hidden className="size-4" />{t('Condition')}</Button>
        {depth < 3 && <Button look="quiet" onClick={() => onChange({ ...value, items: [...value.items, { any: !value.any, items: [first(columns)] }] })}><Plus aria-hidden className="size-4" />{t('Group')}</Button>}
      </div>
    </div>
  )
}

function Row({ columns, value, onChange }: { columns: Column[]; value: Extract<Condition, { path: string }>; onChange: (value: Condition) => void }) {
  const column = columns.find((item) => item.name === value.path) ?? columns[0]
  return (
    <div className="grid flex-1 gap-2 sm:grid-cols-3">
      <Select label={t('Column')} value={column.name} onChange={(path) => {
        const next = columns.find((item) => item.name === path)!
        onChange({ path, operator: operatorsFor(next)[0], value: startValue(next) })
      }}>
        {columns.map((item) => <option key={item.name} value={item.name}>{item.label}</option>)}
      </Select>
      <Select label={t('Comparison')} value={value.operator} onChange={(operator) => onChange({ ...value, operator: operator as Operator, value: withShape(value.value, operator === 'in', column) })}>
        {operatorsFor(column).map((item) => <option key={item} value={item}>{t(operators[item])}</option>)}
      </Select>
      {value.operator === 'in' ? <Several column={column} value={Array.isArray(value.value) ? value.value : []} onChange={(next) => onChange({ ...value, value: next })} /> : needsValue(value.operator) && (column.choices || column.type === 'boolean' ? (
        <Select label={t('Value')} value={String(value.value)} onChange={(text) => onChange({ ...value, value: column.choices ? text : text === 'true' })}>
          {column.choices?.map((choice) => <option key={choice.value} value={String(choice.value)}>{choice.label}</option>)
            ?? [true, false].map((item) => <option key={String(item)} value={String(item)}>{formatValue(item, column)}</option>)}
        </Select>
      ) : (
        <input
          aria-label={t('Value')}
          className="field"
          type={column.type === 'date' ? 'date' : column.type === 'dateTime' ? 'datetime-local' : column.type === 'text' ? 'text' : 'number'}
          step="any"
          value={String(value.value ?? '')}
          onChange={(event) => onChange({ ...value, value: event.target.value })}
        />
      ))}
    </div>
  )
}

/** "Is one of" has a list, every other comparison has one value. */
const withShape = (value: Value, isList: boolean, column: Column): Value =>
  isList === Array.isArray(value) ? value : isList ? (value === '' || value === undefined || value === null ? [] : [value]) : (value as Value[])[0] ?? startValue(column)

function Several({ column, value, onChange }: { column: Column; value: Value[]; onChange: (value: Value[]) => void }) {
  if (!column.choices) {
    return <input aria-label={t('Values, separated by commas')} placeholder={t('Values, separated by commas')} className="field" value={value.join(',')} onChange={(event) => onChange(event.target.value.split(','))} />
  }
  return (
    <fieldset className="flex flex-wrap items-center gap-x-4 gap-y-1">
      <legend className="sr-only">{t('Value')}</legend>
      {column.choices.map((choice) => {
        const isPicked = value.some((item) => String(item) === String(choice.value))
        return (
          <label key={choice.value} className="flex min-h-8 items-center gap-2">
            <input type="checkbox" className="size-4 accent-solid" checked={isPicked} onChange={() => onChange(isPicked ? value.filter((item) => String(item) !== String(choice.value)) : [...value, choice.value])} />
            {choice.label}
          </label>
        )
      })}
    </fieldset>
  )
}
