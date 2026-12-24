import { useCallback, useEffect, useMemo, useState } from 'react'
import type { ConditionGroup, Schema, Sort, Value, WayKind } from '../api'
import { navigate, useRoute } from '../lib/router'

export type RangeValue = { from?: string; to?: string }
export type FilterValue = Value | RangeValue

export type ListState = {
  search: string
  filters: Record<string, FilterValue>
  where?: ConditionGroup
  sort?: Sort[]
  groupBy?: string
  tab?: string
  view?: WayKind
  /** A day in the month that the calendar shows. */
  day?: string
  page: number
  pageSize?: number
  /** Shows the deleted records instead. */
  trashed?: boolean
}

const empty: ListState = { search: '', filters: {}, page: 1 }

function parse<T>(text: string | null): T | undefined {
  try {
    return text ? JSON.parse(text) : undefined
  } catch {
    return undefined
  }
}

export function readState(query: URLSearchParams): ListState {
  const sort = query.get('sort')?.split(',').filter(Boolean)
  return {
    search: query.get('q') ?? '',
    filters: parse(query.get('filter')) ?? {},
    where: parse(query.get('where')),
    sort: sort?.map((item) => (item.startsWith('-') ? { path: item.slice(1), descending: true } : { path: item })),
    groupBy: query.get('group') ?? undefined,
    tab: query.get('tab') ?? undefined,
    view: (query.get('view') as WayKind) ?? undefined,
    day: query.get('day') ?? undefined,
    page: Math.max(1, Number(query.get('page')) || 1),
    pageSize: Number(query.get('size')) || undefined,
    trashed: query.has('deleted') || undefined,
  }
}

export function writeState(state: ListState) {
  const query = new URLSearchParams()
  if (state.search) query.set('q', state.search)
  if (Object.keys(state.filters).length) query.set('filter', JSON.stringify(state.filters))
  if (state.where?.items.length) query.set('where', JSON.stringify(state.where))
  if (state.sort?.length) query.set('sort', state.sort.map((item) => (item.descending ? '-' : '') + item.path).join(','))
  if (state.groupBy) query.set('group', state.groupBy)
  if (state.tab) query.set('tab', state.tab)
  if (state.view) query.set('view', state.view)
  if (state.day) query.set('day', state.day)
  if (state.page > 1) query.set('page', String(state.page))
  if (state.pageSize) query.set('size', String(state.pageSize))
  if (state.trashed) query.set('deleted', '1')
  const text = query.toString()
  return text ? '?' + text : ''
}

const last = new Map<string, string>()

/** The list as this person left it, for the way back from a record. */
export const listPath = (name: string) => name + (last.get(name) ?? '')

type Change = (change: Partial<ListState>) => void

/** Keeps the list in the address, so a link shows the same list and the back button works. */
export function useAddressState(path: string): [ListState, Change] {
  const { query } = useRoute()
  const state = useMemo(() => readState(query), [query])
  useEffect(() => void last.set(path, writeState(state)), [path, state])
  const change = useCallback<Change>(
    (next) => navigate(path + writeState({ ...readState(new URLSearchParams(location.search)), page: 1, ...next }), { replace: true }),
    [path],
  )
  return [state, change]
}

/** For a list inside another page. */
export function useLocalState(): [ListState, Change] {
  const [state, setState] = useState(empty)
  return [state, useCallback((next) => setState((old) => ({ ...old, page: 1, ...next })), [])]
}

export const isFiltered = (state: ListState) => state.search !== '' || Object.keys(state.filters).length > 0 || !!state.where?.items.length

/** The body of a list request. */
export function toRequest(state: ListState, schema: Schema) {
  return {
    search: state.search || undefined,
    filters: Object.keys(state.filters).length ? state.filters : undefined,
    where: state.where?.items.length ? state.where : undefined,
    sort: state.sort,
    groupBy: state.groupBy,
    tab: state.trashed ? undefined : state.tab ?? schema.tabs[0]?.name,
    trashed: state.trashed,
    page: state.page,
    pageSize: state.pageSize ?? schema.pageSize,
  }
}
