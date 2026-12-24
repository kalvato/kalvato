import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { refresh } from '../actions/useActions'
import { request, type Column, type RecordData, type Value } from '../api'
import { isNumeric } from '../lib/format'
import { cx } from '../lib/text'
import { toast } from '../ui/toast'

export const canEditInline = (column: Column, record: RecordData) =>
  column.editable && record.abilities.includes('update') && (column.type === 'boolean' || !!column.choices || ['text', 'integer', 'number', 'date'].includes(column.type))

/** Changes one value without leaving the list. */
export function InlineEdit({ column, record, source }: { column: Column; record: RecordData; source: string }) {
  const client = useQueryClient()
  const saved = record.values[column.name]
  const [value, setValue] = useState<Value>(saved)
  const [busy, setBusy] = useState(false)
  useEffect(() => setValue(saved), [saved])

  const save = async (next: Value) => {
    if (String(next ?? '') === String(saved ?? '')) return
    setValue(next)
    setBusy(true)
    try {
      await request('PUT', `${source}/records/${encodeURIComponent(record.key)}`, { values: { [column.name]: next === '' ? null : next }, original: { [column.name]: saved ?? null } })
    } catch (error) {
      toast(`${column.label}: ${(error as Error & { errors?: Record<string, string[]> }).errors?.[column.name]?.[0] ?? (error as Error).message}`, 'danger')
      setValue(saved)
    } finally {
      setBusy(false)
      await refresh(client)
    }
  }

  const common = { 'aria-label': `${column.label}: ${record.title}`, 'aria-busy': busy || undefined, disabled: busy }
  if (column.type === 'boolean') return <input {...common} type="checkbox" checked={value === true} onChange={(event) => void save(event.target.checked)} className="block size-4 accent-solid" />
  if (column.choices) {
    return (
      <select {...common} value={String(value ?? '')} onChange={(event) => void save(event.target.value)} className="field min-h-8! w-auto! py-0.5!">
        {(value === null || value === undefined) && <option value="" />}
        {column.choices.map((choice) => <option key={choice.value} value={String(choice.value)}>{choice.label}</option>)}
      </select>
    )
  }
  const isNumber = isNumeric(column)
  return (
    <input
      {...common}
      type={column.type === 'date' ? 'date' : isNumber ? 'number' : 'text'}
      step={column.type === 'integer' ? 1 : 'any'}
      value={String(value ?? '')}
      onChange={(event) => setValue(event.target.value)}
      onBlur={() => void save(value)}
      onKeyDown={(event) => {
        if (event.key === 'Enter') event.currentTarget.blur()
        if (event.key === 'Escape') setValue(saved)
      }}
      className={cx('field min-h-8! py-0.5!', isNumber ? 'w-24! text-end' : 'min-w-32')}
    />
  )
}
