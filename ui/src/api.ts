/** Addresses resolve against <base>, which the server sets to the panel path. */
export const address = (path: string) => new URL(path, document.baseURI).href

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
    /** Messages by field name. */
    readonly errors?: Record<string, string[]>,
    readonly details?: unknown,
  ) {
    super(message)
  }
}

export async function request<T>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const isForm = body instanceof FormData
  let response: Response
  try {
    response = await fetch(address('api/' + path), {
      method,
      signal,
      headers: { Accept: 'application/json', 'X-Kalvato': '1', ...(body === undefined || isForm ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined ? undefined : isForm ? body : JSON.stringify(body),
    })
  } catch (error) {
    if (signal?.aborted) throw error
    throw new ApiError('Could not reach the server. Check your connection.', 0)
  }
  if (response.status === 401) {
    // The session ended. Loading the page again lets the host app show its sign-in page.
    location.reload()
  }
  const isJson = response.headers.get('Content-Type')?.includes('json')
  const data = isJson ? await response.json() : undefined
  if (!response.ok || (!isJson && response.status !== 204)) {
    throw new ApiError(data?.title ?? `The server answered with status ${response.status}.`, response.status, data?.errors, data?.details)
  }
  return data as T
}

export type Value = string | number | boolean | null | undefined | Value[]
export type Ability = 'view' | 'create' | 'update' | 'delete' | 'restore' | 'forceDelete' | 'export' | 'import'
export type Tone = 'neutral' | 'primary' | 'success' | 'warning' | 'danger' | 'info'
export type Choice = { value: string | number; label: string; tone: Tone; icon?: string }
export type Kind =
  | 'text' | 'number' | 'money' | 'date' | 'dateTime' | 'time' | 'boolean'
  | 'badge' | 'icon' | 'image' | 'color' | 'link' | 'json'
export type ValueType = 'text' | 'boolean' | 'date' | 'dateTime' | 'time' | 'integer' | 'number' | 'choice'

export type Column = {
  name: string
  label: string
  kind: Kind
  type: ValueType
  sortable: boolean
  searchable: boolean
  hidden: boolean
  currency?: string
  decimals?: number
  description?: string
  choices?: Choice[]
  linksTo?: string
  /** Calculated in C#, so the database cannot filter by it. */
  computed: boolean
}

export type FilterInfo = {
  name: string
  label: string
  kind: 'select' | 'boolean' | 'dateRange' | 'numberRange' | 'text' | 'toggle'
  type?: ValueType
  choices?: Choice[]
  optionsFrom?: string
}

export type Sort = { path: string; descending?: boolean }
export type Relation = { name: string; label: string; resource?: string; kind: 'collection' | 'manyToMany' }

export type Schema = {
  name: string
  label: string
  pluralLabel: string
  icon?: string
  abilities: Ability[]
  columns: Column[]
  filters: FilterInfo[]
  groups: Choice[]
  defaultSort: Sort[]
  pageSize: number
  emptyText?: string
  entries: Column[]
  relations: Relation[]
}

export type RecordData = {
  key: string
  title: string
  values: Record<string, Value>
  links?: Record<string, string>
  related?: Record<string, string>
  abilities: Ability[]
  group?: Value
}

export type ListData = {
  rows: RecordData[]
  total: { value: number; isExact: boolean }
  hasMore: boolean
  totals: Record<string, Partial<Record<'count' | 'sum' | 'average' | 'min' | 'max', Value>>>
}

export type Operator =
  | 'equal' | 'notEqual' | 'less' | 'lessOrEqual' | 'greater' | 'greaterOrEqual'
  | 'contains' | 'startsWith' | 'endsWith' | 'in' | 'isNull' | 'isNotNull'
export type Condition = { path: string; operator: Operator; value?: Value } | ConditionGroup
export type ConditionGroup = { items: Condition[]; any?: boolean }

export type Option = { value: string; label: string }
export type MenuItem = { name: string; label: string; icon?: string; group?: string }
export type Meta = { name: string; version: string; status: string; user?: string; resources: MenuItem[] }
