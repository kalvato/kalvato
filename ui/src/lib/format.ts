import type { Column, DateUnit, Value } from '../api'
import { locale, t } from './text'

type Shape = Pick<Column, 'kind' | 'type' | 'currency' | 'decimals' | 'choices'>

const cache = new Map<string, Intl.NumberFormat | Intl.DateTimeFormat>()

function numbers(options: Intl.NumberFormatOptions) {
  const key = 'n' + locale() + JSON.stringify(options)
  if (!cache.has(key)) cache.set(key, new Intl.NumberFormat(locale(), options))
  return cache.get(key) as Intl.NumberFormat
}

function dates(options: Intl.DateTimeFormatOptions) {
  const key = 'd' + locale() + JSON.stringify(options)
  if (!cache.has(key)) cache.set(key, new Intl.DateTimeFormat(locale(), options))
  return cache.get(key) as Intl.DateTimeFormat
}

/** Large and exact numbers arrive as text. The formatter reads text without rounding it. */
export function formatNumber(value: Value, options: Intl.NumberFormatOptions = {}) {
  return numbers(options).format(value as Intl.StringNumericLiteral)
}

export function formatDate(value: string) {
  const date = new Date(value.length === 10 ? value + 'T00:00:00' : value)
  return isNaN(+date) ? value : dates({ dateStyle: 'medium' }).format(date)
}

export function formatDateTime(value: string) {
  if (value.length === 10) return formatDate(value)
  const date = new Date(value)
  return isNaN(+date) ? value : dates({ dateStyle: 'medium', timeStyle: 'short' }).format(date)
}

export function formatMonth(value: string) {
  const date = new Date(value.slice(0, 7) + '-01T00:00:00')
  return isNaN(+date) ? value : dates({ month: 'long', year: 'numeric', calendar: 'gregory' }).format(date)
}

/** The months in the language of the reader. A stored month belongs to this calendar, also where another one is in use. */
export const monthNames = () => Array.from({ length: 12 }, (_, month) => dates({ month: 'long', calendar: 'gregory' }).format(new Date(2026, month, 1)))

export function formatTime(value: string) {
  const date = new Date('2000-01-01T' + value)
  return isNaN(+date) ? value : dates({ timeStyle: 'short' }).format(date)
}

/** The days of a month in the calendar of the reader, filled up to whole weeks. */
export function monthOf(day: Date) {
  const number = new Intl.DateTimeFormat(`${locale()}-u-nu-latn`, { day: 'numeric' })
  const of = (date: Date) => Number(number.formatToParts(date).find((part) => part.type === 'day')!.value)
  const plus = (date: Date, days: number) => new Date(date.getFullYear(), date.getMonth(), date.getDate() + days)
  const first = plus(day, 1 - of(day))
  const later = plus(first, 32)
  const next = plus(later, 1 - of(later))
  const start = plus(first, -((first.getDay() - firstWeekday() + 7) % 7))
  const days: Date[] = []
  for (let date = start; date < next || days.length % 7; date = plus(date, 1)) days.push(date)
  return { first, next, previous: plus(first, -1), days, title: dates({ month: 'long', year: 'numeric' }).format(first) }
}

export function firstWeekday() {
  const place = new Intl.Locale(locale()).maximize() as Intl.Locale & { getWeekInfo?: () => { firstDay: number }; weekInfo?: { firstDay: number } }
  return ((place.getWeekInfo?.() ?? place.weekInfo)?.firstDay ?? 1) % 7
}

export const formatDay = (date: Date, options: Intl.DateTimeFormatOptions) => dates(options).format(date)

/** The day as text, without a time zone. */
export const dayText = (date: Date) => `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`

/** Turns a value into plain text. */
export function formatValue(value: Value, column: Shape): string {
  if (value === null || value === undefined || value === '') return ''
  if (Array.isArray(value)) return value.map((item) => formatValue(item, column)).join(', ')
  if (typeof value === 'object') return JSON.stringify(value)
  const choice = column.choices?.find((item) => String(item.value) === String(value))
  if (choice) return choice.label
  if (typeof value === 'boolean') return value ? t('Yes') : t('No')
  switch (column.kind) {
    case 'money':
      return column.currency
        ? formatNumber(value, { style: 'currency', currency: column.currency, minimumFractionDigits: column.decimals, maximumFractionDigits: column.decimals })
        : formatNumber(value, { minimumFractionDigits: column.decimals ?? 2, maximumFractionDigits: column.decimals ?? 2 })
    case 'number':
      return formatNumber(value, column.decimals === undefined ? { maximumFractionDigits: 20 } : { minimumFractionDigits: column.decimals, maximumFractionDigits: column.decimals })
    case 'date':
      return formatDate(String(value))
    case 'dateTime':
      return formatDateTime(String(value))
    case 'time':
      return formatTime(String(value))
    case 'month':
      return formatMonth(String(value))
    default:
      return String(value)
  }
}

export const isNumeric = (column: Pick<Column, 'kind'>) => column.kind === 'number' || column.kind === 'money'

/** The name of a step of a chart. Labels on an axis are short, others are complete. */
export function formatStep(label: string, unit?: DateUnit, full = false) {
  const date = new Date(label + 'T00:00:00')
  if (!unit || isNaN(+date)) return label
  return dates(
    unit === 'year' ? { year: 'numeric' }
      : unit === 'month' ? { month: full ? 'long' : 'short', year: full ? 'numeric' : '2-digit' }
      : full ? { dateStyle: 'full' } : { month: 'short', day: 'numeric' },
  ).format(date)
}

const units = [['year', 31_536_000], ['month', 2_592_000], ['day', 86_400], ['hour', 3600], ['minute', 60]] as const

/** For example "5 minutes ago" or "in 3 days". A date without a time counts whole days, so it says "today" from morning to evening. */
export function formatAgo(value: string) {
  const relative = new Intl.RelativeTimeFormat(locale(), { numeric: 'auto' })
  const isDay = value.length === 10
  const now = new Date()
  // Days are counted in UTC, where every day has 24 hours.
  const seconds = (isDay ? +new Date(value) - Date.UTC(now.getFullYear(), now.getMonth(), now.getDate()) : +new Date(value) - +now) / 1000
  if (isNaN(seconds)) return value
  const [unit, size] = units.find(([, size]) => Math.abs(seconds) >= size) ?? (isDay ? units[2] : units[4])
  return relative.format(Math.trunc(seconds / size), unit)
}
