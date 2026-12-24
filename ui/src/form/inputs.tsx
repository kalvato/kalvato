import { ArrowDown, ArrowUp, Check, Copy, Eye, EyeOff, GripVertical, Paperclip, RefreshCw, Star, Trash2, Upload } from 'lucide-react'
import { useEffect, useId, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { request, type Choice, type Field, type Option, type Value } from '../api'
import { fileAddress, fileName, isAddress } from '../lib/files'
import { formatNumber, monthNames } from '../lib/format'
import { cx, t } from '../lib/text'
import { Button, Icon } from '../ui/parts'
import { toast } from '../ui/toast'
import { sendFile } from './upload'
import type { FormTarget } from './useForm'

export type Common = { id: string; disabled: boolean; 'aria-invalid': boolean; 'aria-describedby'?: string; 'aria-required'?: true }
type Change = (value: Value) => void

export function CopyButton({ value, label, className }: { value: string; label: string; className?: string }) {
  const [isDone, setIsDone] = useState(false)
  useEffect(() => {
    if (!isDone) return
    const timer = setTimeout(() => setIsDone(false), 1500)
    return () => clearTimeout(timer)
  }, [isDone])
  return (
    <button
      type="button"
      title={t('Copy')}
      aria-label={`${t('Copy')}: ${label}`}
      onClick={(event) => {
        event.stopPropagation()
        void navigator.clipboard.writeText(value).then(() => { setIsDone(true); toast(t('Copied.')) }, () => toast(t('Could not copy.'), 'danger'))
      }}
      className={cx('inline-flex size-6 shrink-0 items-center justify-center rounded text-muted hover:bg-hover hover:text-ink', className)}
    >
      {isDone ? <Check aria-hidden className="size-3.5 text-ok" /> : <Copy aria-hidden className="size-3.5" />}
    </button>
  )
}

/** Fills in the fixed parts of a text such as "(999) 999-9999" while someone types. */
export function applyMask(mask: string, text: string) {
  const letters = [...text].filter((letter) => /[\p{L}\d]/u.test(letter))
  let result = ''
  for (const part of mask) {
    if (part !== '9' && part !== 'a' && part !== '*') {
      if (!letters.length) break
      result += part
      // A pasted text can hold the fixed letters or digits already.
      if (letters[0] === part) letters.shift()
      continue
    }
    const fits = part === '9' ? /\d/ : part === 'a' ? /\p{L}/u : /./
    while (letters.length && !fits.test(letters[0])) letters.shift()
    if (!letters.length) break
    result += letters.shift()
  }
  return result
}

export function TextInput({ field, common, value, onChange }: { field: Field; common: Common; value: string; onChange: Change }) {
  const list = useId()
  const type = field.kind === 'email' ? 'email' : field.kind === 'url' ? 'url' : field.kind === 'phone' ? 'tel' : 'text'
  const input = (
    <input
      {...common}
      type={type}
      dir={type === 'text' ? undefined : 'ltr'}
      autoComplete="off"
      list={field.suggestions ? list : undefined}
      placeholder={field.placeholder ?? (field.mask ? field.mask.replaceAll(/[9a*]/g, '_') : field.kind === 'url' ? 'https://' : undefined)}
      value={value}
      onChange={(event) => {
        const next = event.target.value
        // Taking a letter away must not put the fixed part back.
        onChange(field.mask && next.length > value.length ? applyMask(field.mask, next) : next)
      }}
      className={cx('field', type !== 'text' && 'text-start')}
    />
  )
  return (
    <>
      {input}
      {field.suggestions && <datalist id={list}>{field.suggestions.map((text) => <option key={text} value={text} />)}</datalist>}
    </>
  )
}

const letters = 'abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!#%+-=?'
const generate = () => Array.from(crypto.getRandomValues(new Uint32Array(20)), (number) => letters[number % letters.length]).join('')

export function PasswordInput({ field, common, value, onChange }: { field: Field; common: Common; value: string; onChange: Change }) {
  const [isShown, setIsShown] = useState(false)
  return (
    <div className="flex gap-1">
      <input
        {...common}
        type={isShown ? 'text' : 'password'}
        dir="ltr"
        autoComplete="new-password"
        placeholder={field.placeholder ?? (field.saved ? t('Leave empty to keep it') : undefined)}
        value={value}
        onChange={(event) => onChange(event.target.value)}
        className="field text-start"
      />
      {!field.readOnly && (
        <>
          <Button look="quiet" square aria-pressed={isShown} title={isShown ? t('Hide') : t('Show')} aria-label={`${isShown ? t('Hide') : t('Show')}: ${field.label}`} onClick={() => setIsShown(!isShown)}>
            {isShown ? <EyeOff aria-hidden className="size-4" /> : <Eye aria-hidden className="size-4" />}
          </Button>
          <Button look="quiet" square title={t('Make a strong one')} aria-label={`${t('Make a strong one')}: ${field.label}`} onClick={() => { onChange(generate()); setIsShown(true) }}>
            <RefreshCw aria-hidden className="size-4" />
          </Button>
        </>
      )}
    </div>
  )
}

export function SliderInput({ field, common, value, onChange }: { field: Field; common: Common; value: Value; onChange: Change }) {
  const { min = 0, max = 100, step = 1 } = field
  const isSet = value !== null && value !== undefined && value !== ''
  const number = isSet ? Number(value) : min
  const text = `${field.prefix ?? ''}${formatNumber(number, { maximumFractionDigits: 10 })}${field.suffix ?? ''}`
  const { 'aria-required': _, ...rest } = common
  return (
    <div className="flex min-h-8.5 items-center gap-3">
      <input {...rest} type="range" min={min} max={max} step={step} value={number} aria-valuetext={isSet ? text : t('Empty')} onChange={(event) => onChange(event.target.value)} className="h-5 min-w-0 flex-1 cursor-pointer accent-solid" />
      <output className={cx('min-w-12 text-end tabular-nums', !isSet && 'text-muted')}>{isSet ? text : t('Empty')}</output>
    </div>
  )
}

export function RatingInput({ field, value, onChange, describedBy }: { field: Field; value: Value; onChange: Change; describedBy?: string }) {
  const name = useId()
  const number = Number(value ?? 0)
  return (
    <div className="flex min-h-8.5 items-center gap-1">
      {Array.from({ length: field.max ?? 5 }, (_, index) => index + 1).map((star) => (
        <label key={star} className={cx('rounded has-focus-visible:outline-2 has-focus-visible:outline-accent', !field.readOnly && 'cursor-pointer')}>
          <input type="radio" name={name} disabled={field.readOnly} aria-describedby={describedBy} checked={number === star} onChange={() => onChange(star)} className="sr-only" />
          <Star aria-hidden className={cx('size-6', star <= number ? 'fill-warn text-warn' : 'text-control')} />
          <span className="sr-only">{t('{count} of {total}', { count: star, total: field.max ?? 5 })}</span>
        </label>
      ))}
      {number > 0 && !field.required && !field.readOnly && <Button look="quiet" onClick={() => onChange(null)}>{t('Clear')}</Button>}
    </div>
  )
}

export function MonthInput({ field, common, value, onChange }: { field: Field; common: Common; value: string; onChange: Change }) {
  const [year, setYear] = useState(value.slice(0, 4))
  const [month, setMonth] = useState(value.slice(5, 7))
  useEffect(() => {
    if (!value) return
    setYear(value.slice(0, 4))
    setMonth(value.slice(5, 7))
  }, [value])
  const set = (nextYear: string, nextMonth: string) => {
    setYear(nextYear)
    setMonth(nextMonth)
    if (!nextYear && !nextMonth) onChange(null)
    else if (/^\d{4}$/.test(nextYear) && nextMonth) onChange(field.type === 'text' ? `${nextYear}-${nextMonth}` : `${nextYear}-${nextMonth}-01`)
  }
  return (
    <div className="flex gap-2">
      <select {...common} value={month} onChange={(event) => set(year || (event.target.value ? String(new Date().getFullYear()) : ''), event.target.value)} className="field">
        <option value="">{t('Month')}</option>
        {monthNames().map((name, index) => <option key={name} value={String(index + 1).padStart(2, '0')}>{name}</option>)}
      </select>
      <input type="number" aria-label={`${field.label}: ${t('Year')}`} disabled={common.disabled} aria-invalid={common['aria-invalid']} min={1000} max={9999} placeholder={t('Year')} value={year} onChange={(event) => set(event.target.value, month)} className="field w-28!" />
    </div>
  )
}

/** Every choice is visible. The choices are fixed, or come from linked records. */
export function CheckboxListInput({ field, value, onChange, describedBy, source, body }: {
  field: Field; value: string[]; onChange: Change; describedBy?: string; source: string; body: object
}) {
  const { data } = useQuery({
    queryKey: ['options', source, '', body],
    queryFn: ({ signal }) => request<Option[]>('POST', source, { ...body, search: '' }, signal),
    enabled: field.linked,
  })
  const choices: Pick<Choice, 'value' | 'label' | 'icon'>[] = field.linked ? data ?? [] : field.choices ?? []
  const isButtons = field.kind === 'buttons'
  return (
    <div className={isButtons ? 'flex flex-wrap gap-2' : 'grid grid-cols-[repeat(auto-fill,minmax(11rem,1fr))] gap-x-4'}>
      {choices.map((choice) => {
        const key = String(choice.value)
        return (
          <label key={key} className={cx('flex min-h-8 items-center gap-2', field.readOnly ? 'opacity-60' : 'cursor-pointer', isButtons && 'min-h-9! rounded-lg border border-control px-3 has-checked:border-accent has-checked:bg-accent/8 has-checked:font-medium has-focus-visible:outline-2 has-focus-visible:outline-accent')}>
            <input
              type="checkbox"
              disabled={field.readOnly}
              aria-describedby={describedBy}
              checked={value.includes(key)}
              onChange={(event) => onChange(event.target.checked ? choices.map((item) => String(item.value)).filter((item) => item === key || value.includes(item)) : value.filter((item) => item !== key))}
              className={isButtons ? 'sr-only' : 'size-4 accent-solid'}
            />
            {choice.icon && <Icon name={choice.icon} />}
            {choice.label}
          </label>
        )
      })}
    </div>
  )
}

/** Moves things in a list with a drag, or with two buttons for everyone who uses a keyboard. */
export function useOrder(count: number, move: (from: number, to: number) => void) {
  const from = useRef<number>(undefined)
  const [over, setOver] = useState<number>()
  return {
    over,
    row: (index: number) => ({
      onDragOver: (event: DragEvent) => {
        if (from.current === undefined) return
        event.preventDefault()
        setOver(index)
      },
      onDrop: (event: DragEvent) => {
        if (from.current === undefined) return
        event.preventDefault()
        event.stopPropagation()
        if (from.current !== index) move(from.current, index)
        from.current = undefined
        setOver(undefined)
      },
    }),
    handle: (index: number) => (
      <span
        draggable
        aria-hidden
        title={t('Drag to move')}
        onDragStart={(event) => { from.current = index; event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', '') }}
        onDragEnd={() => { from.current = undefined; setOver(undefined) }}
        className="flex size-6 cursor-grab items-center justify-center text-muted"
      >
        <GripVertical className="size-4" />
      </span>
    ),
    buttons: (index: number, name: string) => (
      <>
        <Button look="quiet" square disabled={index === 0} aria-label={t('Move {name} up', { name })} onClick={() => move(index, index - 1)}><ArrowUp aria-hidden className="size-4" /></Button>
        <Button look="quiet" square disabled={index === count - 1} aria-label={t('Move {name} down', { name })} onClick={() => move(index, index + 1)}><ArrowDown aria-hidden className="size-4" /></Button>
      </>
    ),
  }
}

export const moved = <T,>(list: T[], from: number, to: number) => list.toSpliced(from, 1).toSpliced(to, 0, list[from])

export function FilesInput({ id, field, value, onChange, target, nested, describedBy, invalid }: {
  id: string; field: Field; value: string[]; onChange: Change; target: FormTarget; nested?: string; describedBy?: string; invalid: boolean
}) {
  const input = useRef<HTMLInputElement>(null)
  const latest = useRef(value)
  latest.current = value
  const [local, setLocal] = useState<Record<string, { name: string; url: string }>>({})
  const [busy, setBusy] = useState(0)
  const [errors, setErrors] = useState<string[]>([])
  const [isOver, setIsOver] = useState(false)
  const order = useOrder(value.length, (from, to) => onChange(moved(value, from, to)))
  const all = useRef(local)
  all.current = local
  useEffect(() => () => Object.values(all.current).forEach((file) => URL.revokeObjectURL(file.url)), [])

  const send = async (files: File[]) => {
    const room = (field.maxItems ?? 100) - value.length
    setErrors(files.length > room ? [t('There can be at most {count}.', { count: field.maxItems ?? 100 })] : [])
    for (const file of files.slice(0, Math.max(0, room))) {
      setBusy((count) => count + 1)
      try {
        const stored = await sendFile(file, field, target, nested)
        setLocal((old) => ({ ...old, [stored]: { name: file.name, url: URL.createObjectURL(file) } }))
        latest.current = [...latest.current, stored]
        onChange(latest.current)
      } catch (problem) {
        setErrors((old) => [...old, `${file.name}: ${(problem as Error).message}`])
      } finally {
        setBusy((count) => count - 1)
      }
    }
    if (input.current) input.current.value = ''
  }
  const urlOf = (file: string) => local[file]?.url ?? (target.id && !file.startsWith('upload:') ? fileAddress(target.source, target.id, (nested ?? field.name).split(':')[0], file, true) : isAddress(file) ? file : undefined)
  const nameOf = (file: string) => local[file]?.name ?? fileName(file)

  return (
    <div
      onDragOver={(event) => { if (event.dataTransfer.types.includes('Files')) { event.preventDefault(); setIsOver(true) } }}
      onDragLeave={() => setIsOver(false)}
      onDrop={(event) => {
        if (!event.dataTransfer.files.length) return
        event.preventDefault()
        setIsOver(false)
        if (!field.readOnly) void send([...event.dataTransfer.files])
      }}
      className={cx('rounded-lg border border-dashed p-3', isOver ? 'border-accent bg-accent/5' : invalid ? 'border-danger' : 'border-control')}
    >
      {value.length > 0 && (
        <ul className={cx('mb-3 grid gap-2', field.kind === 'images' && 'grid-cols-[repeat(auto-fill,minmax(9rem,1fr))]')}>
          {value.map((file, index) => {
            const url = urlOf(file)
            const tools = !field.readOnly && (
              <span className="flex items-center">
                {order.handle(index)}
                {order.buttons(index, nameOf(file))}
                <Button look="quiet" square aria-label={t('Remove {name}', { name: nameOf(file) })} onClick={() => onChange(value.filter((item) => item !== file))}><Trash2 aria-hidden className="size-4" /></Button>
              </span>
            )
            return (
              <li key={file} {...order.row(index)} className={cx('min-w-0 rounded-lg border bg-surface p-1.5', order.over === index ? 'border-accent' : 'border-line')}>
                {field.kind === 'images'
                  ? <>{url ? <img src={url} alt={nameOf(file)} className="mb-1 aspect-4/3 w-full rounded-md object-cover" /> : <p className="truncate p-2">{nameOf(file)}</p>}{tools}</>
                  : (
                    <span className="flex items-center gap-2">
                      <Paperclip aria-hidden className="ms-1 size-4 shrink-0 text-muted" />
                      {url ? <a href={url} target="_blank" rel="noreferrer" className="min-w-0 flex-1 truncate text-accent hover:underline">{nameOf(file)}</a> : <span className="min-w-0 flex-1 truncate">{nameOf(file)}</span>}
                      {tools}
                    </span>
                  )}
              </li>
            )
          })}
        </ul>
      )}
      <div className="flex flex-wrap items-center gap-3">
        <input ref={input} id={id} type="file" multiple aria-describedby={describedBy} accept={field.extensions?.join(',')} disabled={field.readOnly} onChange={(event) => void send([...(event.target.files ?? [])])} className="sr-only" tabIndex={-1} />
        {!field.readOnly && (
          <>
            <Button busy={busy > 0} disabled={value.length >= (field.maxItems ?? 100)} onClick={() => input.current?.click()} aria-label={`${t('Choose files')}: ${field.label}`}>
              {busy === 0 && <Upload aria-hidden className="size-4" />}{t('Choose files')}
            </Button>
            <span className="text-muted">{t('or drop them here')}</span>
          </>
        )}
      </div>
      {errors.map((error) => <p key={error} role="alert" className="mt-1 text-danger">{error}</p>)}
    </div>
  )
}

export function Slim({ children }: { children: ReactNode }) {
  return <div className="flex items-center gap-1 [&>:first-child]:min-w-0 [&>:first-child]:flex-1">{children}</div>
}
