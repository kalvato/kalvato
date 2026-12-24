import { Check, X } from 'lucide-react'
import { createContext, use } from 'react'
import { fileAddress, fileName } from '../lib/files'
import { useDisplay } from '../plugins'
import type { Column, RecordData } from '../api'
import { formatValue } from '../lib/format'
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
  const content = <Content column={column} record={record} full={full} />
  if (second === undefined || second === null || second === '') return content
  return (
    <>
      <div>{content}</div>
      <div className="text-xs text-muted">{value === second ? null : String(second)}</div>
    </>
  )
}

function Content({ column, record, full }: { column: Column; record: RecordData; full: boolean }) {
  const value = record.values[column.name]
  const source = use(FileSource)
  if (value === null || value === undefined || value === '') {
    return <span className="text-muted">{full && <span aria-hidden>–</span>}<span className="sr-only">{t('Empty')}</span></span>
  }

  const text = formatValue(value, column)
  const link = record.links?.[column.name]
  const related = column.linksTo && record.related?.[column.name]
  if (link) return <a href={link} target={/^https?:/.test(link) ? '_blank' : undefined} rel="noreferrer" className={linkClass}><bdi>{text}</bdi></a>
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
      return <img src={fileAddress(source, record.key, column.name, String(value))} alt="" loading="lazy" className={cx('rounded-md object-cover', full ? 'max-h-64' : 'size-9')} />
    case 'file':
      return <a href={fileAddress(source, record.key, column.name, String(value))} target="_blank" rel="noreferrer" className={linkClass}>{fileName(String(value))}</a>
    case 'tags':
      return <span className="inline-flex flex-wrap gap-1">{(Array.isArray(value) ? value : [value]).map((item) => <span key={String(item)} className="token">{String(item)}</span>)}</span>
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
    default:
      return full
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
