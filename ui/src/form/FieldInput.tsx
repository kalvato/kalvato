import { Bold, ChevronDown, Copy, Eye, Italic, Link, List, Pencil, Plus, Trash2, X } from 'lucide-react'
import { lazy, Suspense, useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { request, type Choice, type Field, type FormSchema, type Item, type Value, type Values } from '../api'
import { formatValue } from '../lib/format'
import { cx, t } from '../lib/text'
import { Layout } from '../ui/Layout'
import { Picker, useNames } from '../ui/Picker'
import { Button, Icon, Loading, Popover } from '../ui/parts'
import { useControl, type ControlProps } from '../plugins'
import { UploadInput } from './upload'
import { toast } from '../ui/toast'
import { same, type Errors, type FormTarget } from './useForm'

const RichText = lazy(() => import('./RichText'))
const CodeInput = lazy(() => import('./CodeInput'))

export type FieldContext = {
  target: FormTarget
  /** The values of the whole form. Lists can depend on them. */
  values: Values
  /** True when the options of lists depend on other fields. */
  isLive: boolean
  /** The repeater that holds the field. */
  nested?: string
  /** Opens the form of another resource and returns the new record. */
  create: (resource: string, done: (key: string) => void) => void
}

type Props = { field: Field; value: Value; onChange: (value: Value) => void; error?: string; errors: Errors; context: FieldContext; prefix?: string; bare?: boolean }

/** One field with its label, help and message. */
export function FieldInput(props: Props) {
  const { field, error, bare } = props
  const id = useId()
  if (field.kind === 'hidden') return null
  const described = [error && `${id}-error`, field.help && `${id}-help`].filter(Boolean).join(' ') || undefined
  const isInline = field.kind === 'checkbox' || field.kind === 'toggle'
  const isGroup = field.kind === 'radio' || field.kind === 'buttons' || field.kind === 'repeater' || field.kind === 'keyValue'
  const mark = field.required && !field.readOnly && !isInline ? <span aria-hidden className="text-danger"> *</span> : null
  const control = <Control {...props} id={id} describedBy={described} />
  return (
    <div data-field={(props.prefix ?? '') + field.name} role={isGroup ? 'group' : undefined} aria-labelledby={isGroup ? `${id}-label` : undefined}>
      {isInline ? (
        <div className="flex min-h-9 items-center gap-3">
          {control}
          <label id={`${id}-label`} htmlFor={id} className={bare ? 'sr-only' : 'font-medium'}>{field.label}</label>
        </div>
      ) : (
        <>
          {isGroup
            ? <span id={`${id}-label`} className={bare ? 'sr-only' : 'mb-1.5 block font-medium'}>{field.label}{mark}</span>
            : <label id={`${id}-label`} htmlFor={id} className={bare ? 'sr-only' : 'mb-1.5 block font-medium'}>{field.label}{mark}</label>}
          {control}
        </>
      )}
      {field.help && <p id={`${id}-help`} className="mt-1 text-xs text-muted">{field.help}</p>}
      {error && <p id={`${id}-error`} className="mt-1 text-danger">{error}</p>}
    </div>
  )
}

function Control({ field, value, onChange, error, errors, context, prefix = '', id, describedBy }: Props & { id: string; describedBy?: string }) {
  const text = value === null || value === undefined ? '' : String(value)
  const common = { id, disabled: field.readOnly, 'aria-invalid': !!error, 'aria-describedby': describedBy, 'aria-required': field.required || undefined }

  switch (field.kind) {
    case 'longText':
      return <textarea {...common} rows={4} placeholder={field.placeholder} value={text} onChange={(event) => onChange(event.target.value)} className="field [field-sizing:content] min-h-24" />
    case 'markdown':
      return <MarkdownInput {...common} label={field.label} placeholder={field.placeholder} value={text} onChange={onChange} />
    case 'number':
    case 'money':
      return (
        <Affix before={field.prefix ?? (field.kind === 'money' ? field.currency : undefined)} after={field.suffix}>
          <input {...common} type="number" inputMode="decimal" step={field.type === 'integer' ? 1 : 'any'} min={field.min} max={field.max} placeholder={field.placeholder} value={text} onChange={(event) => onChange(event.target.value)} className="field tabular-nums" />
        </Affix>
      )
    case 'select':
      return field.linked ? <LinkInput field={field} value={value} onChange={onChange} context={context} {...{ id, describedBy, invalid: !!error }} />
        : (
          <span className="relative block">
            <select {...common} value={text} onChange={(event) => onChange(event.target.value || null)} className="field appearance-none pe-8">
              {(!field.required || !text) && <option value="">{field.placeholder ?? t('Not set')}</option>}
              {(field.choices ?? []).map((choice) => <option key={choice.value} value={String(choice.value)}>{choice.label}</option>)}
            </select>
            <ChevronDown aria-hidden className="pointer-events-none absolute end-2.5 top-1/2 size-4 -translate-y-1/2 text-muted" />
          </span>
        )
    case 'checkbox':
      return <input {...common} type="checkbox" checked={value === true} onChange={(event) => onChange(event.target.checked)} className="size-4 accent-solid" />
    case 'toggle':
      return (
        <input {...common} type="checkbox" role="switch" checked={value === true} onChange={(event) => onChange(event.target.checked)}
          className="relative h-5 w-9 shrink-0 cursor-pointer appearance-none rounded-full bg-control transition-colors before:absolute before:start-0.5 before:top-0.5 before:size-4 before:rounded-full before:bg-white before:transition-transform checked:bg-solid checked:before:translate-x-4 disabled:cursor-default disabled:opacity-60 rtl:checked:before:-translate-x-4" />
      )
    case 'radio':
    case 'buttons':
      return <ChoiceInput field={field} value={text} onChange={onChange} describedBy={describedBy} />
    case 'date':
      return <input {...common} type="date" value={text.slice(0, 10)} onChange={(event) => onChange(event.target.value || null)} className="field" />
    case 'dateTime':
      return <input {...common} type="datetime-local" value={toLocal(text, field.utc)} onChange={(event) => onChange(event.target.value ? (field.utc ? new Date(event.target.value).toISOString() : event.target.value) : null)} className="field" />
    case 'time':
      return <input {...common} type="time" value={text.slice(0, 5)} onChange={(event) => onChange(event.target.value || null)} className="field" />
    case 'file':
    case 'image':
      return field.readOnly ? <p>{text || t('Empty')}</p> : <UploadInput id={id} field={field} value={value} onChange={onChange} target={context.target} nested={context.nested} describedBy={describedBy} invalid={!!error} />
    case 'richText':
      return <Suspense fallback={<Loading />}><RichText id={id} value={text} onChange={onChange} labelledBy={`${id}-label`} describedBy={describedBy} invalid={!!error} disabled={field.readOnly} /></Suspense>
    case 'code':
      return <Suspense fallback={<Loading />}><CodeInput id={id} value={text} onChange={onChange} language={field.language ?? 'json'} labelledBy={`${id}-label`} describedBy={describedBy} invalid={!!error} disabled={field.readOnly} /></Suspense>
    case 'tags':
      return <TagsInput {...common} label={field.label} placeholder={field.placeholder} value={(value ?? []) as string[]} onChange={onChange} />
    case 'keyValue':
      return <KeyValueInput value={(value ?? {}) as Record<string, Value>} onChange={onChange} disabled={field.readOnly} />
    case 'color':
      return (
        <div className="flex gap-2">
          <input type="color" aria-label={t('Pick a color')} disabled={field.readOnly} value={/^#[0-9a-f]{6}$/i.test(text) ? text : '#7c3aed'} onChange={(event) => onChange(event.target.value)} className="h-9 w-12 shrink-0 cursor-pointer rounded-lg border border-control bg-surface p-1" />
          <input {...common} type="text" placeholder="#7c3aed" value={text} onChange={(event) => onChange(event.target.value)} className="field" />
        </div>
      )
    case 'repeater':
      return <RepeaterInput field={field} value={(value ?? []) as unknown as Item[]} onChange={(items) => onChange(items as unknown as Value)} errors={errors} context={context} prefix={prefix} />
    case 'custom':
      return <CustomInput id={id} field={field} value={value} onChange={onChange} disabled={field.readOnly} invalid={!!error} describedBy={describedBy} />
    default:
      return (
        <Affix before={field.prefix} after={field.suffix}>
          <input {...common} type="text" autoComplete="off" placeholder={field.placeholder} value={text} onChange={(event) => onChange(event.target.value)} className="field" />
        </Affix>
      )
  }
}

/** A point in time is shown in the time zone of the reader. */
function toLocal(text: string, isUtc: boolean) {
  if (!text) return ''
  if (!isUtc) return text.slice(0, 16)
  const date = new Date(text)
  if (isNaN(+date)) return ''
  return new Date(+date - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16)
}

function Affix({ before, after, children }: { before?: string; after?: string; children: ReactNode }) {
  if (!before && !after) return children
  return (
    <span className="flex items-stretch gap-0 [&>.field]:min-w-0 [&>.field:not(:first-child)]:rounded-s-none [&>.field:not(:last-child)]:rounded-e-none">
      {before && <span className="flex items-center rounded-s-lg border border-e-0 border-control bg-hover px-3 text-muted">{before}</span>}
      {children}
      {after && <span className="flex items-center rounded-e-lg border border-s-0 border-control bg-hover px-3 text-muted">{after}</span>}
    </span>
  )
}

function ChoiceInput({ field, value, onChange, describedBy }: { field: Field; value: string; onChange: (value: Value) => void; describedBy?: string }) {
  const name = useId()
  const isButtons = field.kind === 'buttons'
  return (
    <div className={cx('flex flex-wrap', isButtons ? 'gap-2' : 'flex-col gap-1')}>
      {(field.choices ?? []).map((choice: Choice) => (
        <label key={choice.value} className={cx('flex min-h-9 items-center gap-2', field.readOnly ? 'opacity-60' : 'cursor-pointer', isButtons && 'rounded-lg border border-control px-3 has-checked:border-accent has-checked:bg-accent/8 has-checked:font-medium has-[:focus-visible]:outline-2 has-[:focus-visible]:outline-offset-2 has-[:focus-visible]:outline-accent')}>
          <input type="radio" name={name} disabled={field.readOnly} aria-describedby={describedBy} checked={String(choice.value) === value} onChange={() => onChange(choice.value)} className={isButtons ? 'sr-only' : 'size-4 accent-solid'} />
          {choice.icon && <Icon name={choice.icon} />}
          {choice.label}
        </label>
      ))}
    </div>
  )
}

/** Picks linked records. */
function LinkInput({ field, value, onChange, context, id, describedBy, invalid }: {
  field: Field; value: Value; onChange: (value: Value) => void; context: FieldContext; id: string; describedBy?: string; invalid: boolean
}) {
  const { target, nested, isLive, values } = context
  const keys = field.many ? ((value ?? []) as string[]) : value ? [String(value)] : []
  const source = `${target.source}/form/options`
  const body = { key: target.id, action: target.action, nested, field: field.name, values: isLive ? values : undefined }
  const nameOf = useNames(source, keys, { ...body, values: undefined })
  const pick = (next: string[]) => onChange(field.many ? next : next[0] ?? null)
  return (
    <div className="flex items-start gap-2">
      <div className="min-w-0 flex-1">
        <Popover
          id={id}
          disabled={field.readOnly}
          describedBy={describedBy}
          invalid={invalid}
          className="field justify-start! border-control! text-start font-normal! whitespace-normal!"
          button={(
            <>
              <span className="flex min-w-0 flex-1 flex-wrap gap-1">
                {keys.length === 0 ? <span className="text-muted">{field.placeholder ?? t('Pick')}</span>
                  : field.many ? keys.map((key) => <span key={key} className="token">{nameOf(key)}</span>)
                  : <span className="truncate">{nameOf(keys[0])}</span>}
              </span>
              <ChevronDown aria-hidden className="size-4 shrink-0 text-muted" />
            </>
          )}
        >
          {(close) => (
            <div className="p-2">
              <Picker autoFocus label={field.label} source={source} body={body} multiple={field.many} value={keys} onChange={(next) => { pick(next); if (!field.many) close() }} />
              {field.createsIn && (
                <Button look="quiet" className="mt-1 w-full justify-start!" onClick={() => { close(); context.create(field.createsIn!, (key) => pick(field.many ? [...keys, key] : [key])) }}>
                  <Plus aria-hidden className="size-4" />{t('Add new')}
                </Button>
              )}
            </div>
          )}
        </Popover>
      </div>
      {keys.length > 0 && !field.required && !field.readOnly && (
        <Button look="quiet" square aria-label={`${t('Clear')}: ${field.label}`} onClick={() => pick([])}><X aria-hidden className="size-4" /></Button>
      )}
    </div>
  )
}

function MarkdownInput({ value, onChange, label, ...rest }: { id: string; label: string; value: string; onChange: (value: Value) => void; disabled: boolean; placeholder?: string }) {
  const area = useRef<HTMLTextAreaElement>(null)
  const [html, setHtml] = useState<string>()
  const wrap = (before: string, after = before) => {
    const { selectionStart: start, selectionEnd: end } = area.current!
    onChange(value.slice(0, start) + before + value.slice(start, end) + after + value.slice(end))
    requestAnimationFrame(() => {
      area.current?.focus()
      area.current?.setSelectionRange(start + before.length, end + before.length)
    })
  }
  const line = (mark: string) => {
    const start = value.lastIndexOf('\n', area.current!.selectionStart - 1) + 1
    onChange(value.slice(0, start) + mark + value.slice(start))
    area.current?.focus()
  }
  const tools = [
    { name: 'Bold', Icon: Bold, run: () => wrap('**') },
    { name: 'Italic', Icon: Italic, run: () => wrap('_') },
    { name: 'Link', Icon: Link, run: () => wrap('[', '](https://)') },
    { name: 'List', Icon: List, run: () => line('- ') },
  ]
  const preview = async () => setHtml(html === undefined ? (await request<{ html: string }>('POST', 'markdown', { text: value })).html : undefined)
  return (
    <div className="rounded-lg border border-control bg-surface focus-within:outline-2 focus-within:outline-accent has-[[aria-invalid=true]]:border-danger">
      <div role="group" aria-label={t('Formatting')} className="flex items-center gap-0.5 border-b border-line p-1">
        {html === undefined && !rest.disabled && tools.map(({ name, Icon, run }) => (
          <button key={name} type="button" title={t(name)} aria-label={t(name)} onClick={run} className="flex size-7 items-center justify-center rounded text-muted hover:bg-hover hover:text-ink"><Icon aria-hidden className="size-4" /></button>
        ))}
        <button type="button" onClick={() => void preview()} className="ms-auto flex h-7 items-center gap-1.5 rounded px-2 text-muted hover:bg-hover hover:text-ink">
          {html === undefined ? <Eye aria-hidden className="size-4" /> : <Pencil aria-hidden className="size-4" />}
          {html === undefined ? t('Preview') : t('Write')}
        </button>
      </div>
      {/* The server returns HTML that it has already made safe. */}
      {html === undefined
        ? <textarea ref={area} {...rest} rows={6} value={value} onChange={(event) => onChange(event.target.value)} className="block min-h-32 w-full rounded-b-lg px-3 py-2 outline-none [field-sizing:content]" />
        : <div aria-label={`${t('Preview')}: ${label}`} className="prose min-h-32 px-3 py-2" dangerouslySetInnerHTML={{ __html: html }} />}
    </div>
  )
}

function TagsInput({ value, onChange, label, ...rest }: { value: string[]; onChange: (value: Value) => void; label: string; id: string; disabled: boolean; placeholder?: string }) {
  const [text, setText] = useState('')
  const add = () => {
    const next = text.split(',').map((item) => item.trim()).filter((item) => item && !value.includes(item))
    if (next.length) onChange([...value, ...next])
    setText('')
  }
  return (
    <div className="field flex flex-wrap items-center gap-1 py-1! has-[input:focus-visible]:outline-2 has-[input:focus-visible]:outline-accent">
      {value.map((tag) => (
        <span key={tag} className="token">
          {tag}
          {!rest.disabled && <button type="button" aria-label={t('Remove {name}', { name: tag })} onClick={() => onChange(value.filter((item) => item !== tag))} className="-me-1 flex size-5 items-center justify-center rounded-full"><X aria-hidden className="size-3" /></button>}
        </span>
      ))}
      <input
        {...rest}
        type="text"
        value={text}
        onChange={(event) => setText(event.target.value)}
        onBlur={add}
        onKeyDown={(event) => {
          if (event.key === 'Enter' || event.key === ',') {
            event.preventDefault()
            add()
          } else if (event.key === 'Backspace' && !text && value.length) onChange(value.slice(0, -1))
        }}
        placeholder={rest.placeholder ?? t('Type and press Enter')}
        className="min-h-6 min-w-32 flex-1 bg-transparent outline-none"
      />
    </div>
  )
}

function KeyValueInput({ value, onChange, disabled }: { value: Record<string, Value>; onChange: (value: Value) => void; disabled: boolean }) {
  // Two rows can have the same name while someone is typing, so the rows live here.
  const [rows, setRows] = useState(() => Object.entries(value).map(([name, item]) => [name, typeof item === 'string' ? item : JSON.stringify(item)] as [string, string]))
  const change = (next: [string, string][]) => {
    setRows(next)
    onChange(Object.fromEntries(next.filter(([name]) => name)))
  }
  return (
    <div className="flex flex-col gap-2">
      {rows.map(([name, item], index) => (
        <div key={index} className="flex gap-2">
          <input aria-label={t('Name')} disabled={disabled} value={name} onChange={(event) => change(rows.with(index, [event.target.value, item]))} className="field" />
          <input aria-label={t('Value')} disabled={disabled} value={item} onChange={(event) => change(rows.with(index, [name, event.target.value]))} className="field" />
          {!disabled && <Button look="quiet" square aria-label={t('Remove {name}', { name })} onClick={() => change(rows.toSpliced(index, 1))}><X aria-hidden className="size-4" /></Button>}
        </div>
      ))}
      {!disabled && <Button className="self-start" onClick={() => change([...rows, ['', '']])}><Plus aria-hidden className="size-4" />{t('Add')}</Button>}
    </div>
  )
}

let nextRow = 1

/** Linked records that are edited inside the form. Simple ones become a table, longer ones become boxes. */
function RepeaterInput({ field, value, onChange, errors, context, prefix }: {
  field: Field; value: Item[]; onChange: (value: Item[]) => void; errors: Errors; context: FieldContext; prefix: string
}) {
  const form = field.items as FormSchema
  const marks = useRef(new WeakMap<object, string>())
  const markOf = (item: Item) => {
    if (item.key) return item.key
    if (!marks.current.has(item.values)) marks.current.set(item.values, `new${nextRow++}`)
    return marks.current.get(item.values)!
  }
  const set = (index: number, name: string, next: Value) => {
    const values = { ...value[index].values, [name]: next }
    if (!value[index].key) marks.current.set(values, markOf(value[index]))
    onChange(value.with(index, { ...value[index], values }))
    if (form.live.includes(name)) void ask(markOf({ ...value[index], values }), name, values)
  }

  /** The rules of a row are written in C#, so the server works out what a change means for the rest of the row. */
  const latest = useRef(value)
  useEffect(() => void (latest.current = value), [value])
  const [rows, setRows] = useState<Record<string, FormSchema>>({})
  const ask = async (mark: string, changed: string, sent: Values) => {
    const { target } = context
    const next = await request<FormSchema>('POST', `${target.source}/form`, { key: target.id, action: target.action, nested: field.name, values: sent, changed })
      .catch((error: Error) => void toast(error.message, 'danger'))
    const index = latest.current.findIndex((item) => markOf(item) === mark)
    if (!next || index < 0) return
    const current = latest.current[index]
    // A newer change of the same field has its own answer.
    if (!same(current.values[changed], sent[changed])) return
    const values = { ...current.values }
    for (const [name, item] of Object.entries(next.values)) if (name !== changed && same(values[name], sent[name])) values[name] = item
    if (!current.key) marks.current.set(values, mark)
    setRows((old) => ({ ...old, [mark]: next }))
    onChange(latest.current.with(index, { ...current, values }))
  }
  const add = (values: Values = form.values) => onChange([...value, { values: { ...values } }])
  const fields = form.fields.filter((item) => item.kind !== 'hidden')
  const isTable = fields.length <= 5 && fields.every((item) => !['longText', 'richText', 'markdown', 'code', 'keyValue', 'file', 'image', 'radio', 'buttons'].includes(item.kind))
  const canAdd = !field.readOnly && value.length < (field.maxItems ?? 100)

  const input = (item: Item, index: number, child: Field, bare: boolean) => {
    const path = `${prefix}${field.name}.${index}.`
    const own = rows[markOf(item)]
    const state = own ? own.fields.find((other) => other.name === child.name) : child
    return state && (
      <FieldInput
        field={field.readOnly ? { ...state, readOnly: true } : state}
        value={item.values[child.name]}
        onChange={(next) => set(index, child.name, next)}
        error={errors[path + child.name]?.[0]}
        errors={errors}
        prefix={path}
        bare={bare}
        context={{ ...context, nested: field.name, values: item.values, isLive: form.live.length > 0 }}
      />
    )
  }
  const tools = (item: Item, index: number) => !field.readOnly && (
    <span className="flex">
      <Button look="quiet" square aria-label={t('Copy row {number}', { number: index + 1 })} disabled={!canAdd} onClick={() => add(item.values)}><Copy aria-hidden className="size-4" /></Button>
      <Button look="quiet" square aria-label={t('Remove row {number}', { number: index + 1 })} onClick={() => onChange(value.toSpliced(index, 1))}><Trash2 aria-hidden className="size-4" /></Button>
    </span>
  )

  return (
    <div className="flex flex-col gap-3">
      {value.length > 0 && (isTable ? (
        <div className="relative overflow-x-auto rounded-lg border border-line">
          <table className="w-full">
            <thead>
              <tr className="border-b border-line text-xs text-muted">
                {fields.map((child) => <th key={child.name} scope="col" className="px-3 py-2 text-start font-medium">{child.label}{child.required && <span aria-hidden className="text-danger"> *</span>}</th>)}
                <th className="w-0"><span className="sr-only">{t('Tools')}</span></th>
              </tr>
            </thead>
            <tbody>
              {value.map((item, index) => (
                <tr key={markOf(item)} className="border-b border-line align-top last:border-0">
                  {fields.map((child) => <td key={child.name} className={cx('px-2 py-2', child.linked ? 'min-w-52' : 'min-w-28')}>{input(item, index, child, true)}</td>)}
                  <td className="py-2 pe-2">{tools(item, index)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : value.map((item, index) => (
        <div key={markOf(item)} className="rounded-lg border border-line p-4">
          <div className="mb-2 flex items-center justify-between text-muted">{index + 1}{tools(item, index)}</div>
          <Layout
            node={form.layout}
            span={(name) => fields.find((child) => child.name === name)?.span ?? 1}
            render={(name) => {
              const child = fields.find((child) => child.name === name)
              return child && input(item, index, child, false)
            }}
          />
        </div>
      )))}
      {canAdd && <Button className="self-start" onClick={() => add()}><Plus aria-hidden className="size-4" />{t('Add row')}</Button>}
    </div>
  )
}

/** The text of a value, to compare two versions of it. */
export function describe(field: Field, value: Value, names?: (key: string) => string): string {
  if (field.kind === 'repeater') return t('{count} rows', { count: ((value ?? []) as Value[]).length })
  if (field.linked) return (field.many ? ((value ?? []) as string[]) : value ? [String(value)] : []).map((key) => names?.(key) ?? key).join(', ') || t('Empty')
  const kind = field.kind === 'money' || field.kind === 'number' || field.kind === 'date' || field.kind === 'dateTime' || field.kind === 'time' ? field.kind : 'text'
  return formatValue(value, { ...field, type: field.type === 'key' ? 'text' : field.type, kind }) || t('Empty')
}


function CustomInput(props: ControlProps) {
  const Control = useControl(props.field.component ?? '')
  return Control ? <Control {...props} /> : <p role="alert" className="text-danger">{t('The component “{name}” is not loaded.', { name: props.field.component ?? '' })}</p>
}
