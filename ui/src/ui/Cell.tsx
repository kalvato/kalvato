import { Check, Star, X } from 'lucide-react'
import { createContext, use } from 'react'
import { fileAddress, fileName } from '../lib/files'
import { useDisplay } from '../plugins'
import type { Column, RecordData } from '../api'
import { CopyButton } from '../form/inputs'
import { formatAgo, formatNumber, formatValue } from '../lib/format'
import { Link, recordPath } from '../lib/router'
import { cx, t } from '../lib/text'
import { Badge, Icon } from './parts'

/** The address of the list that the records come from. Files are loaded from there. */
export const FileSource = createContext('')

const linkClass = 'underline decoration-control/50 underline-offset-4 hover:text-accent hover:decoration-current'

/** Shows one value of a record. */
export function Cell({ column, record, full = false }: { column: Column; record: RecordData; full?: boolean }) {
  const value = record.values[column.name]
  const second = column.description ? record.values[column.description] : undefined
  const isEmpty = value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)
  let content = <Content column={column} record={record} full={full} />
  if (!isEmpty && (column.prefix || column.suffix)) content = <>{column.prefix && <span className="text-muted">{column.prefix} </span>}{content}{column.suffix && <span className="text-muted"> {column.suffix}</span>}</>
  if (column.strong) content = <strong className="font-semibold">{content}</strong>
  if (!isEmpty && column.copyable) content = <span className="inline-flex max-w-full items-center gap-1 [&>a]:min-w-0 [&>a]:break-words">{content}<CopyButton value={formatPlain(value)} label={column.label} /></span>
  if (second === undefined || second === null || second === '') return content
  return (
    <>
      <div>{content}</div>
      <div className="text-xs text-muted">{value === second ? null : String(second)}</div>
    </>
  )
}

const formatPlain = (value: RecordData['values'][string]) => (Array.isArray(value) ? value.join(', ') : typeof value === 'object' ? JSON.stringify(value) : String(value))

/** The first letters of the first and the last word. */
const initials = (name: string) => {
  const words = name.split(/\s+/).filter((word) => /[\p{L}\d]/u.test(word))
  return [words[0], words.length > 1 ? words[words.length - 1] : undefined].map((word) => (word ? [...word][0] : '')).join('').toUpperCase()
}

type BlockView = { label: string; icon?: string; fields: (Column & { value: RecordData['values'][string] })[] }

function Content({ column, record, full, fileField }: {
  column: Column; record: RecordData; full: boolean
  /** For a value inside a block: the field that holds all blocks. */
  fileField?: string
}) {
  const value = record.values[column.name]
  const source = use(FileSource)
  if (column.kind === 'avatar') {
    const size = full ? 'size-16 text-xl' : 'size-8 text-xs'
    return value
      ? <img src={fileAddress(source, record.key, column.name, String(value))} alt="" loading="lazy" className={cx('shrink-0 rounded-full object-cover', size)} />
      : <span aria-hidden className={cx('inline-flex shrink-0 items-center justify-center rounded-full bg-accent/12 font-semibold text-ink', size)}>{initials(record.title)}</span>
  }
  if (value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)) {
    return <span className="text-muted">{full && <span aria-hidden>–</span>}<span className="sr-only">{t('Empty')}</span></span>
  }

  const text = formatValue(value, column)
  const link = record.links?.[column.name]
  const related = column.linksTo && record.related?.[column.name]
  if (link) return <a href={link} target={/^https?:/.test(link) ? '_blank' : undefined} rel="noreferrer" className={cx(linkClass, link.startsWith('tel:') && 'whitespace-nowrap')}><bdi>{text}</bdi></a>
  if (related) return <Link to={recordPath(column.linksTo!, related)} className={linkClass}>{text}</Link>

  switch (column.kind) {
    case 'badge':
      return (
        <span className="inline-flex flex-wrap gap-1">
          {(Array.isArray(value) ? value : [value]).map((item) => {
            const choice = column.choices?.find((choice) => String(choice.value) === String(item))
            return <Badge key={String(item)} choice={choice}>{String(item)}</Badge>
          })}
        </span>
      )
    case 'boolean':
      return (
        <span className={cx('inline-flex items-center gap-1.5', value ? 'text-ok' : 'text-muted')}>
          {value ? <Check aria-hidden className="size-4" /> : <X aria-hidden className="size-4" />}
          <span className={full ? '' : 'sr-only'}>{text}</span>
        </span>
      )
    case 'icon': {
      const choice = column.choices?.find((item) => String(item.value) === String(value))
      return (
        <span className={`tone-${choice?.tone ?? 'neutral'} text-(--tone)`} title={text}>
          <Icon name={choice?.icon ?? String(value)} className="size-5" />
          <span className="sr-only">{text}</span>
        </span>
      )
    }
    case 'image':
      if (fileField) return <img src={fileAddress(source, record.key, fileField, String(value), true)} alt="" loading="lazy" className="max-h-64 rounded-md object-cover" />
      return <img src={fileAddress(source, record.key, column.name, String(value))} alt="" loading="lazy" className={cx('rounded-md object-cover', full ? 'max-h-64' : 'size-9')} />
    case 'images': {
      const list = value as string[]
      if (full) {
        return (
          <span className="flex flex-wrap gap-2">
            {list.map((file) => {
              const url = fileAddress(source, record.key, fileField ?? column.name, file, true)
              return <a key={file} href={url} target="_blank" rel="noreferrer" aria-label={fileName(file)}><img src={url} alt="" loading="lazy" className="h-32 rounded-md object-cover" /></a>
            })}
          </span>
        )
      }
      return (
        <span className="flex items-center -space-x-2 rtl:space-x-reverse">
          {list.slice(0, 3).map((file) => <img key={file} src={fileAddress(source, record.key, fileField ?? column.name, file, true)} alt="" loading="lazy" className="size-8 rounded-full border-2 border-bg object-cover" />)}
          {list.length > 3 && <span className="ps-3 text-xs text-muted">+{formatNumber(list.length - 3)}</span>}
        </span>
      )
    }
    case 'files':
      return (
        <span className="flex flex-col items-start">
          {(value as string[]).map((file) => <a key={file} href={fileAddress(source, record.key, fileField ?? column.name, file, true)} target="_blank" rel="noreferrer" className={linkClass}>{fileName(file)}</a>)}
        </span>
      )
    case 'progress': {
      const max = column.max ?? 100
      const share = Math.max(0, Math.min(100, (Number(value) / max) * 100))
      const label = max === 100 ? `${formatNumber(value, { maximumFractionDigits: 1 })}%` : `${formatNumber(value)} / ${formatNumber(max)}`
      return (
        <span className="flex min-w-32 items-center gap-2">
          <span aria-hidden className="h-1.5 min-w-16 flex-1 overflow-hidden rounded-full bg-line"><span className="block h-full rounded-full bg-solid" style={{ width: `${share}%` }} /></span>
          <span className="text-xs tabular-nums">{label}</span>
        </span>
      )
    }
    case 'rating': {
      const max = column.max ?? 5
      return (
        <span className="inline-flex" title={formatNumber(value, { maximumFractionDigits: 1 })}>
          {Array.from({ length: max }, (_, index) => <Star key={index} aria-hidden className={cx('size-4', index < Math.round(Number(value)) ? 'fill-warn text-warn' : 'text-control')} />)}
          <span className="sr-only">{t('{count} of {total}', { count: formatNumber(value), total: formatNumber(max) })}</span>
        </span>
      )
    }
    case 'blocks': {
      const blocks = value as unknown as BlockView[]
      if (!full) return <span>{t('{count} blocks', { count: blocks.length })}</span>
      return (
        <span className="flex flex-col gap-3">
          {blocks.map((block, index) => (
            <span key={index} className="block rounded-xl border border-line p-4">
              <span className="mb-2 flex items-center gap-2 text-xs font-medium text-muted">{block.icon && <Icon name={block.icon} />}{block.label}</span>
              <span className="flex flex-col gap-2">
                {block.fields.map((field) => (
                  <span key={field.name} className="block">
                    <span className="block text-xs text-muted">{field.label}</span>
                    <Content column={field} record={{ ...record, values: { [field.name]: field.value }, links: undefined, related: undefined }} fileField={column.name} full />
                  </span>
                ))}
              </span>
            </span>
          ))}
        </span>
      )
    }
    case 'file':
      if (fileField) return <a href={fileAddress(source, record.key, fileField, String(value), true)} target="_blank" rel="noreferrer" className={linkClass}>{fileName(String(value))}</a>
      return <a href={fileAddress(source, record.key, column.name, String(value))} target="_blank" rel="noreferrer" className={linkClass}>{fileName(String(value))}</a>
    case 'tags':
      return <span className="inline-flex flex-wrap gap-1">{(Array.isArray(value) ? value : [value]).map((item) => <span key={String(item)} className="token">{column.choices?.find((choice) => String(choice.value) === String(item))?.label ?? String(item)}</span>)}</span>
    case 'keyValue':
      return full ? (
        <table>
          <tbody>
            {Object.entries(value as object).map(([name, item]) => (
              <tr key={name} className="border-b border-line last:border-0">
                <th scope="row" className="py-1 pe-6 text-start font-medium">{name}</th>
                <td className="py-1 wrap-anywhere">{typeof item === 'string' ? item : JSON.stringify(item)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : <span className="line-clamp-2 max-w-md">{Object.entries(value as object).map(([name, item]) => `${name}: ${item}`).join(', ')}</span>
    case 'richText':
    case 'markdown':
      // The server has already removed everything unsafe from this HTML.
      return full ? <div className="prose" dangerouslySetInnerHTML={{ __html: String(value) }} />
        : <span className="line-clamp-2 max-w-md">{new DOMParser().parseFromString(String(value), 'text/html').body.textContent}</span>
    case 'custom':
      return <Custom column={column} record={record} full={full} />
    case 'color':
      return (
        <span className="inline-flex items-center gap-2">
          <span aria-hidden className="size-4 rounded-full border border-line" style={{ background: String(value) }} />
          {text}
        </span>
      )
    case 'json':
      return full
        ? <pre className="max-h-80 overflow-auto rounded-lg bg-hover p-3 text-xs whitespace-pre-wrap">{pretty(value)}</pre>
        : <code className="block max-w-xs truncate text-xs">{text}</code>
    case 'dateTime':
      if (column.relative) return <time dateTime={String(value)} title={text} className="whitespace-nowrap">{formatAgo(String(value))}</time>
      return <span className="whitespace-nowrap">{text}</span>
    default:
      return full || column.wrapped
        ? <span className="wrap-anywhere whitespace-pre-line"><bdi>{text}</bdi></span>
        : <span className="line-clamp-2 max-w-md" title={text.length > 60 ? text : undefined}><bdi>{text}</bdi></span>
  }
}

function Custom({ column, record, full }: { column: Column; record: RecordData; full: boolean }) {
  const Display = useDisplay(column.component ?? '')
  const value = record.values[column.name]
  return Display ? <Display column={column} record={record} value={value} full={full} /> : <span>{formatValue(value, column)}</span>
}

function pretty(value: unknown) {
  try {
    return JSON.stringify(typeof value === 'string' ? JSON.parse(value) : value, null, 2)
  } catch {
    return String(value)
  }
}
