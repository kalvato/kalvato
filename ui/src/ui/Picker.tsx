import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Check } from 'lucide-react'
import { useEffect, useId, useRef, useState } from 'react'
import { request, type Option } from '../api'
import { cx, t } from '../lib/text'
import { useDelayed } from './parts'

/** Names of picked records. The server returns only records that this person may see. */
export function useNames(source: string, keys: string[], body?: object) {
  const { data, isFetching } = useQuery({
    queryKey: ['options', source, 'names', keys, body],
    queryFn: ({ signal }) => request<Option[]>('POST', source, { ...body, keys }, signal),
    enabled: keys.length > 0,
    placeholderData: keepPreviousData,
  })
  return (key: string) => data?.find((item) => item.value === key)?.label ?? (isFetching ? '…' : key)
}

/** A search box with a list below it. Arrow keys move through the list and Enter picks. */
export function Picker({ source, body, options, value, onChange, multiple, autoFocus, label }: {
  /** Address of the options on the server. Leave out when all options are given. */
  source?: string
  /** Sent along with the search text. */
  body?: object
  options?: Option[]
  value: string[]
  onChange: (value: string[]) => void
  multiple?: boolean
  autoFocus?: boolean
  label: string
}) {
  const id = useId()
  const [search, setSearch] = useState('')
  const [active, setActive] = useState(0)
  const list = useRef<HTMLUListElement>(null)
  const delayed = useDelayed(search, 200)
  const { data, isPending, error } = useQuery({
    queryKey: ['options', source, delayed, body],
    queryFn: ({ signal }) => request<Option[]>('POST', source!, { ...body, search: delayed }, signal),
    enabled: source !== undefined,
    placeholderData: keepPreviousData,
  })
  const items = source ? data ?? [] : (options ?? []).filter((item) => item.label.toLowerCase().includes(search.trim().toLowerCase()))
  const current = Math.min(active, items.length - 1)

  useEffect(() => {
    list.current?.children[current]?.scrollIntoView({ block: 'nearest' })
  }, [current])

  const pick = (item: Option | undefined) => {
    if (!item) return
    const isPicked = value.includes(item.value)
    onChange(multiple ? (isPicked ? value.filter((key) => key !== item.value) : [...value, item.value]) : [item.value])
  }

  return (
    <div className="w-72 max-w-full">
      <input
        role="combobox"
        aria-expanded
        aria-controls={id}
        aria-activedescendant={items.length ? `${id}-${current}` : undefined}
        aria-label={label}
        autoFocus={autoFocus}
        autoComplete="off"
        placeholder={t('Search')}
        value={search}
        onChange={(event) => {
          setSearch(event.target.value)
          setActive(0)
        }}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault()
            setActive(Math.max(0, Math.min(items.length - 1, current + (event.key === 'ArrowDown' ? 1 : -1))))
          } else if (event.key === 'Enter') {
            event.preventDefault()
            pick(items[current])
          }
        }}
        className="field"
      />
      <ul ref={list} id={id} role="listbox" aria-label={label} aria-multiselectable={multiple} className="mt-1 max-h-60 overflow-auto">
        {items.map((item, index) => {
          const isPicked = value.includes(item.value)
          return (
            <li
              key={item.value}
              id={`${id}-${index}`}
              role="option"
              aria-selected={isPicked}
              onMouseDown={(event) => event.preventDefault()}
              onMouseMove={() => index !== current && setActive(index)}
              onClick={() => pick(item)}
              className={cx('flex min-h-8 cursor-pointer items-center gap-2 rounded-md px-2 py-1', index === current && 'bg-hover')}
            >
              <Check aria-hidden className={cx('size-4 shrink-0 text-accent', !isPicked && 'invisible')} />
              <span className="wrap-anywhere">{item.label}</span>
            </li>
          )
        })}
      </ul>
      <p role="status" className={cx('px-2 text-muted', items.length === 0 && 'py-2')}>
        {items.length > 0 ? '' : error ? error.message : source && isPending ? t('Loading') : t('Nothing found')}
      </p>
    </div>
  )
}
