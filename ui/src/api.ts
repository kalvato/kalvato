import { t } from './lib/text'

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

export async function request<T>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown, signal?: AbortSignal, headers?: Record<string, string>): Promise<T> {
  const isFile = body instanceof Blob
  let response: Response
  try {
    response = await fetch(address('api/' + path), {
      method,
      signal,
      headers: { Accept: 'application/json', 'X-Kalvato': '1', ...(body === undefined || isFile ? {} : { 'Content-Type': 'application/json' }), ...headers },
      body: body === undefined ? undefined : isFile ? body : JSON.stringify(body),
    })
  } catch (error) {
    if (signal?.aborted) throw error
    throw new ApiError(t('Could not reach the server. Check your connection.'), 0)
  }
  if (response.status === 401) {
    // The session ended. Loading the page again lets the host app show its sign-in page.
    location.reload()
  }
  const isJson = response.headers.get('Content-Type')?.includes('json')
  const data = isJson ? await response.json() : undefined
  if (!response.ok || (!isJson && response.status !== 204)) {
    throw new ApiError(data?.title ?? t('The server answered with status {status}.', { status: response.status }), response.status, data?.errors, data?.details)
  }
  return data as T
}

export type Value = string | number | boolean | null | undefined | Value[] | { [name: string]: Value }
export type Ability = 'view' | 'create' | 'update' | 'delete' | 'restore' | 'forceDelete' | 'export' | 'import' | 'history' | 'comment'
export type Tone = 'neutral' | 'primary' | 'success' | 'warning' | 'danger' | 'info'
export type Choice = { value: string | number; label: string; tone: Tone; icon?: string }
export type Kind =
  | 'text' | 'number' | 'money' | 'date' | 'dateTime' | 'time' | 'boolean'
  | 'badge' | 'icon' | 'image' | 'color' | 'link' | 'json' | 'richText' | 'markdown' | 'tags' | 'keyValue' | 'file' | 'custom'
  | 'progress' | 'rating' | 'avatar' | 'images' | 'files' | 'month' | 'blocks'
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
  editable: boolean
  component?: string
  max?: number
  relative?: boolean
  copyable?: boolean
  wrapped?: boolean
  strong?: boolean
  prefix?: string
  suffix?: string
  /** A heading that is shared with the columns beside it. */
  heading?: string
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

export type WayKind = 'table' | 'cards' | 'board' | 'calendar' | 'tree'
/** A way to look at a list, next to the table. */
export type Way = {
  kind: WayKind
  /** The field that a drag changes. */
  field?: string
  endField?: string
  type?: ValueType
  choices?: Choice[]
  canBeEmpty: boolean
}

export type Schema = {
  name: string
  label: string
  pluralLabel: string
  icon?: string
  abilities: Ability[]
  columns: Column[]
  filters: FilterInfo[]
  groups: Choice[]
  tabs: { name: string; label: string; icon?: string; tone: Tone }[]
  views: Way[]
  firstView: WayKind
  /** The order of the records can be changed. */
  ordered: boolean
  defaultSort: Sort[]
  pageSize: number
  emptyText?: string
  entries: Column[]
  relations: Relation[]
  viewLayout: LayoutNode
  actions: Action[]
  /** The form opens beside the list. */
  editInPanel: boolean
  single: boolean
  duplicate: boolean
  keepsDeleted: boolean
  attach: boolean
}

export type Action = {
  name: string
  label: string
  icon?: string
  tone: Tone
  places: ('row' | 'page' | 'bulk' | 'list')[]
  confirm?: string
  hasForm: boolean
}

export type LayoutNode = {
  kind: 'field' | 'section' | 'grid' | 'tabs' | 'tab' | 'steps' | 'step' | 'callout' | 'fieldset' | 'split' | 'text' | 'divider'
  field?: string
  title?: string
  text?: string
  icon?: string
  tone: Tone
  columns: number
  collapsed: boolean
  children: LayoutNode[]
}

export type FieldKind =
  | 'text' | 'longText' | 'number' | 'money' | 'select' | 'checkbox' | 'toggle' | 'radio' | 'buttons' | 'date' | 'dateTime' | 'time'
  | 'file' | 'image' | 'richText' | 'markdown' | 'tags' | 'keyValue' | 'color' | 'code' | 'repeater' | 'hidden' | 'custom'
  | 'password' | 'email' | 'url' | 'phone' | 'slider' | 'rating' | 'checkboxList' | 'month' | 'files' | 'images' | 'blocks'

export type Field = {
  name: string
  label: string
  kind: FieldKind
  type: ValueType | 'key'
  help?: string
  placeholder?: string
  prefix?: string
  suffix?: string
  currency?: string
  decimals?: number
  choices?: Choice[]
  required: boolean
  readOnly: boolean
  maxLength?: number
  min?: number
  max?: number
  /** Columns of the form. Zero is the whole width. */
  span: number
  language?: string
  many: boolean
  linked: boolean
  createsIn?: string
  extensions?: string[]
  maxBytes?: number
  component?: string
  utc: boolean
  items?: FormSchema
  minItems?: number
  maxItems?: number
  minLength?: number
  step?: number
  mask?: string
  suggestions?: string[]
  copyable?: boolean
  focus?: boolean
  /** A password is stored already. */
  saved?: boolean
  blocks?: Block[]
  /** The rows can be moved. */
  ordered?: boolean
}

export type Block = { name: string; label: string; icon?: string; form: FormSchema }
export type BlockItem = { type: string; values: Values }

export type Values = Record<string, Value>
export type FormSchema = { layout: LayoutNode; fields: Field[]; values: Values; live: string[] }
export type Item = { key?: string | null; values: Values }
export type BulkResult = {
  changed: number
  skipped: number
  result?: { message?: string; tone: Tone; open?: string; file?: { name: string; contentType: string; content: string } }
}

export type RecordData = {
  key: string
  title: string
  values: Record<string, Value>
  links?: Record<string, string>
  related?: Record<string, string>
  /** What this person can do with the record. An action is called "action:name". */
  abilities: string[]
  group?: Value
  tone?: Tone
  start?: string
  end?: string
  /** How many records are right below this one in a tree. */
  children?: number
}

export type ChangeKind = 'created' | 'updated' | 'deleted' | 'restored' | 'removed'
export type Origin = 'panel' | 'agent' | 'question' | 'system'
export type ChangedField = Pick<Column, 'name' | 'label' | 'kind' | 'type' | 'currency' | 'decimals' | 'choices'> & { old?: Value; new?: Value; isHidden: boolean }
export type Change = {
  id: string
  kind: ChangeKind
  origin: Origin
  user?: string
  at: string
  key: string
  title: string
  fields: ChangedField[]
  /** Linked records that changed with it. */
  items: { label: string; title: string; kind: ChangeKind; fields: ChangedField[] }[]
  canRestore: boolean
}
export type History = { entries: Change[]; next?: string }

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

export type MenuItem = {
  /** The path below the panel, or the address of another place. */
  name: string
  label: string
  icon?: string
  group?: string
  pageGroup?: string
  isExternal?: boolean
  newTab?: boolean
}
export type MenuGroup = { name: string; icon?: string; collapsed: boolean }
export type MenuBadge = { name: string; text: string; tone: Tone }
export type Tenant = { key: string; title: string }

export type Meta = {
  name: string
  version: string
  status: string
  user?: string
  /** Where people change their password and sign out, when the app uses the sign-in pages of Kalvato. */
  account?: { address: string; signOut: string; actBack?: string }
  logo?: string
  darkLogo?: string
  /** Whose records this panel shows. */
  tenant?: Tenant
  tenantLabel?: string
  hasOtherTenants: boolean
  language: string
  languages: { code: string; name: string }[]
  compact: boolean
  menu: MenuItem[]
  userMenu: MenuItem[]
  groups: MenuGroup[]
  pageGroups: MenuGroup[]
  /** The dashboard on the first page. */
  home?: string
  hasBadges: boolean
  /** The panel has a place for saved views and messages. */
  keepsData: boolean
  hasAgents: boolean
  hasQuestions: boolean
  isLive: boolean
  canShareViews: boolean
  /** This person may send a message to everyone. */
  canAnnounce: boolean
  hasBanner: boolean
}

export type Banner = { text: string; tone: Tone; link?: string; linkLabel?: string; canClose: boolean }
export type Settings = { title: string; changedBy?: string; changedAt?: string }
export type Comment = { id: string; text: string; user?: string; createdAt: string; changedAt?: string; isMine: boolean }
export type Comments = { items: Comment[]; next?: string }

export type SavedView = { id: string; name: string; state: string; isShared: boolean; isMine: boolean }
export type InboxData = {
  unread: number
  items: { id: string; title: string; body?: string; tone: Tone; link?: string; icon?: string; createdAt: string; isRead: boolean }[]
}

/** A personal token. The secret itself is shown once. */
export type Token = { id: string; name: string; hint: string; canWrite: boolean; createdAt: string; expiresAt: string; usedAt?: string }
export type Agents = { address: string; canMakeTokens: boolean; longest: number; tokens: Token[] }
export type AgentCalls = {
  calls: { id: string; tool: string; resource?: string; resourceLabel?: string; key?: string; details?: string; state: 'started' | 'done' | 'failed'; message?: string; user?: string; token?: string; createdAt: string }[]
  next?: string
  isEverybody: boolean
}

/** Found records by resource. */
export type SearchResult = { groups: { resource: string; label: string; icon?: string; hits: { key: string; title: string; detail?: string }[] }[]; isComplete: boolean }
/** Something to start from anywhere. Without a name, it adds a record. */
export type StartCommand = { resource: string; resourceLabel: string; name?: string; label: string; icon?: string }

export type Widget = {
  name: string
  title: string
  kind: 'number' | 'line' | 'bar' | 'pie' | 'table' | 'custom' | 'area' | 'heatmap' | 'feed' | 'activity' | 'note'
  text?: string
  /** Columns out of four. */
  span: number
  currency?: string
  decimals?: number
  component?: string
  lowerIsBetter: boolean
  icon?: string
  links?: { label: string; address: string }[]
  hasPeriod: boolean
  resource?: string
}
export type Dashboard = { name: string; title: string; days?: number; refreshSeconds?: number; widgets: Widget[] }
export type DateUnit = 'day' | 'month' | 'year'
export type NumberData = { value?: Value; previous?: Value; points?: number[]; goal?: Value }
export type ActivityData = { resource: string; label: string; key: string; title: string; kind: ChangeKind; user?: string; at: string }[]
export type ChartData = { labels: string[]; unit?: DateUnit; hasOther?: boolean; series: { name?: string; values: number[] }[] }
export type TableData = { columns: Column[]; rows: RecordData[] }

export type PeriodName =
  | 'today' | 'yesterday' | 'thisWeek' | 'lastWeek' | 'thisMonth' | 'lastMonth' | 'thisQuarter' | 'lastQuarter' | 'thisYear' | 'lastYear'
  | 'last7Days' | 'last30Days' | 'last90Days' | 'last365Days'
export type Measure = 'count' | 'sum' | 'average' | 'min' | 'max'
/** A question about the data. The server checks it before it runs. */
export type Question = {
  resource: string
  show: 'table' | 'number' | 'bar' | 'line' | 'pie'
  where?: Condition
  period?: { path: string; name?: PeriodName; from?: string; to?: string }
  measure?: Measure
  of?: string
  groupBy?: string
  unit?: DateUnit
  splitBy?: string
  sort?: { path: string; descending?: boolean }[]
  limit?: number
}
export type Answer = { question: Question; data: unknown; currency?: string; decimals?: number; total?: { value: number; isExact: boolean } }
export type SavedQuestion = { id: string; name: string; question: Question; dashboard?: string; isShared: boolean; isMine: boolean }
export type Questions = { hasModel: boolean; examples: string[]; resources: { name: string; label: string }[]; dashboards: { name: string; title: string }[] }
/** The fields of one resource, and the names of those that fit in each place. */
export type QuestionFields = { columns: Column[]; measures: string[]; groups: string[]; dates: string[] }

/** Work that goes on in the background. */
export type Job = {
  id: string
  title: string
  state: 'waiting' | 'running' | 'done' | 'failed' | 'cancelled'
  done: number
  total?: number
  failed: number
  message?: string
  fileName?: string
  /** The rows that could not be saved. */
  problemsName?: string
}
export type ImportPlan = {
  headers: string[]
  sample: string[][]
  rows: number
  fields: { name: string; label: string; required: boolean; linked: boolean }[]
  /** Positions of columns by field name. */
  mapping: Record<string, number>
  matchBy: string[]
  dates: 'yearFirst' | 'dayFirst' | 'monthFirst'
}
