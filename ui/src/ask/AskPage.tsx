import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Bookmark, ChartLine, Plus, Table2, Users, X } from 'lucide-react'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import { request, type Answer, type Column, type Condition, type ConditionGroup, type DateUnit, type Measure, type Meta, type PeriodName, type Question, type QuestionFields, type Questions, type SavedQuestion } from '../api'
import { answerWidget, questionPath, Result } from '../dashboard/DashboardPage'
import { formatNumber, formatValue } from '../lib/format'
import { Link, navigate, useRoute } from '../lib/router'
import { cx, t } from '../lib/text'
import { useTitle } from '../lib/title'
import { Builder, operators } from '../list/Filters'
import { Button, Dialog, Failure, Loading, Select } from '../ui/parts'
import { toast } from '../ui/toast'

const shows: Record<Question['show'], string> = { table: 'Table', number: 'Number', bar: 'Bars', line: 'Line', pie: 'Shares' } // texts
const measures: Record<Measure, string> = { count: 'Number of records', sum: 'Total', average: 'Average', min: 'Lowest', max: 'Highest' } // texts
const units: Record<DateUnit, string> = { day: 'Days', month: 'Months', year: 'Years' } // texts
const periods: Record<PeriodName, string> = {
  today: 'Today', yesterday: 'Yesterday', thisWeek: 'This week', lastWeek: 'Last week', // texts
  thisMonth: 'This month', lastMonth: 'Last month', thisQuarter: 'This quarter', lastQuarter: 'Last quarter', // texts
  thisYear: 'This year', lastYear: 'Last year', // texts
  last7Days: 'Last 7 days', last30Days: 'Last 30 days', last90Days: 'Last 90 days', last365Days: 'Last 365 days', // texts
}

function read(text: string | null): Question | undefined {
  try {
    const question = JSON.parse(text ?? '') as Question
    return typeof question?.resource === 'string' ? question : undefined
  } catch {
    return undefined
  }
}

/** Asks about the data, in words or by hand. What was understood always stands next to the answer, and can be changed. */
export default function AskPage({ meta }: { meta: Meta }) {
  useTitle(t('Questions'))
  const { query } = useRoute()
  const { data, error, refetch } = useQuery({ queryKey: ['schema', 'ask'], queryFn: ({ signal }) => request<Questions>('GET', 'ask', undefined, signal) })
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />

  const start: Question = { resource: data.resources[0].name, show: 'table' }
  const question = read(query.get('q')) ?? (data.hasModel ? undefined : start)
  return (
    <>
      <h1 className="mb-4 font-heading text-2xl font-semibold">{t('Questions')}</h1>
      {data.hasModel && <Words examples={question ? [] : data.examples} />}
      {data.hasModel && !question && <Button look="quiet" className="mt-2 px-0!" onClick={() => navigate(questionPath(start))}>{t('Build a question by hand')}</Button>}
      {meta.keepsData && <Saved current={question} />}
      {question && <Asked key={question.resource} question={question} info={data} meta={meta} />}
    </>
  )
}

function Words({ examples }: { examples: string[] }) {
  const client = useQueryClient()
  const id = useId()
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()

  const ask = async (words: string) => {
    if (!words.trim() || busy) return
    setText(words)
    setBusy(true)
    setError(undefined)
    try {
      const answer = await request<Answer>('POST', 'ask', { text: words })
      client.setQueryData(['answer', JSON.stringify(answer.question)], answer)
      navigate(questionPath(answer.question))
    } catch (problem) {
      setError((problem as Error).message)
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="max-w-3xl">
      <form onSubmit={(event: FormEvent) => { event.preventDefault(); void ask(text) }} className="flex gap-2">
        <input autoFocus dir="auto" maxLength={500} aria-label={t('Your question')} aria-invalid={!!error} aria-describedby={`${id}-note${error ? ` ${id}-error` : ''}`} placeholder={t('What would you like to know?')} value={text} onChange={(event) => setText(event.target.value)} className="field min-h-11 flex-1 text-base" />
        <Button type="submit" look="primary" busy={busy} disabled={!text.trim()} className="min-h-11 px-5">{t('Ask')}</Button>
      </form>
      {error && <p id={`${id}-error`} role="alert" dir="auto" className="mt-2 text-danger">{error}</p>}
      <p id={`${id}-note`} className="mt-2 text-xs text-muted">{t('Your question goes to a language model, with the names of fields and some values that this app chose. The answer comes from your own data and is not sent.')}</p>
      {examples.length > 0 && (
        <ul className="mt-6 border-t border-line" aria-label={t('Examples')}>
          {examples.map((example) => <li key={example} className="border-b border-line"><button type="button" disabled={busy} onClick={() => void ask(example)} className="min-h-10 w-full px-1 text-start outline-offset-[-2px] hover:text-accent">{example}</button></li>)}
        </ul>
      )}
    </div>
  )
}

function Saved({ current }: { current?: Question }) {
  const client = useQueryClient()
  const { data = [] } = useQuery({ queryKey: ['questions'], queryFn: ({ signal }) => request<SavedQuestion[]>('GET', 'ask/saved', undefined, signal) })
  if (!data.length) return null
  const now = JSON.stringify(current)
  const remove = async (item: SavedQuestion) => {
    try {
      await request('DELETE', `ask/saved/${item.id}`)
      toast(t('“{name}” was removed.', { name: item.name }))
    } catch (problem) {
      toast((problem as Error).message, 'danger')
    }
    await client.invalidateQueries({ queryKey: ['questions'] })
  }
  return (
    <section aria-labelledby="saved-questions" className="mt-5">
      <h2 id="saved-questions" className="mb-2 text-xs text-muted">{t('Saved questions')}</h2>
      <ul className="flex flex-wrap gap-2">
        {data.map((item) => {
          const isOpen = JSON.stringify(item.question) === now
          return (
            <li key={item.id} className={cx('flex max-w-full items-center rounded-lg border', isOpen ? 'border-accent' : 'border-line')}>
              <Link to={questionPath(item.question)} aria-current={isOpen || undefined} className="flex min-h-9 min-w-0 items-center gap-2 rounded-lg px-3 hover:text-accent">
                <span className="truncate">{item.name}</span>
                {item.isShared && <Users aria-label={t('Shared')} className="size-3.5 shrink-0 text-muted" />}
              </Link>
              {item.isMine && <button type="button" aria-label={t('Remove {name}', { name: item.name })} onClick={() => void remove(item)} className="me-1 flex size-7 items-center justify-center rounded text-muted hover:text-ink"><X aria-hidden className="size-4" /></button>}
            </li>
          )
        })}
      </ul>
    </section>
  )
}

function Asked({ question, info, meta }: { question: Question; info: Questions; meta: Meta }) {
  const [asTable, setAsTable] = useState(false)
  const [isSaving, setIsSaving] = useState(false)
  const fields = useQuery({ queryKey: ['schema', 'ask', question.resource], queryFn: ({ signal }) => request<QuestionFields>('GET', `ask/fields/${encodeURIComponent(question.resource)}`, undefined, signal) })
  const { data, error, isPlaceholderData, refetch } = useQuery({
    queryKey: ['answer', JSON.stringify(question)],
    queryFn: ({ signal }) => request<Answer>('POST', 'ask/answer', question, signal),
    placeholderData: keepPreviousData,
    retry: false,
  })
  const title = info.resources.find((item) => item.name === question.resource)?.label ?? question.resource
  const isChart = data && ['bar', 'line', 'pie'].includes(data.question.show)
  const change = (part: Partial<Question>) => navigate(questionPath({ ...question, ...part }))

  return (
    <>
      <section aria-labelledby="understood" className="mt-6 rounded-xl border border-line bg-surface p-5">
        <h2 id="understood" className="mb-3 font-heading font-semibold">{t('What is asked')}</h2>
        {fields.error ? <Failure error={fields.error} retry={fields.refetch} /> : !fields.data ? <Loading /> : <Controls question={question} info={info} fields={fields.data} change={change} />}
      </section>
      <section aria-label={t('Answer')} className="mt-4 rounded-xl border border-line bg-surface p-5">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="me-auto font-heading font-semibold">{title}</h2>
          {isChart && (
            <Button look="quiet" square aria-label={asTable ? t('Show as chart') : t('Show as table')} title={asTable ? t('Show as chart') : t('Show as table')} onClick={() => setAsTable(!asTable)}>
              {asTable ? <ChartLine aria-hidden className="size-4" /> : <Table2 aria-hidden className="size-4" />}
            </Button>
          )}
          {meta.keepsData && data && !error && <Button onClick={() => setIsSaving(true)}><Bookmark aria-hidden className="size-4" />{t('Save')}</Button>}
        </div>
        <p role="status" className="text-muted">{data?.total && !error && (data.total.isExact ? t('Records: {count}', { count: formatNumber(data.total.value) }) : t('Records: more than {count}', { count: formatNumber(data.total.value) }))}</p>
        <div className={cx('transition-opacity', isPlaceholderData && 'opacity-60')}>
          {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : <Result data={data.data} widget={answerWidget(data, title)} asTable={asTable} />}
        </div>
      </section>
      {isSaving && data && <SaveDialog question={data.question} info={info} canShare={meta.canShareViews} onClose={() => setIsSaving(false)} />}
    </>
  )
}

/** A question with only the parts that its form uses, so that a change of the form never leads to an error. */
function reshape(question: Question, show: Question['show'], { groups, dates }: QuestionFields): Question {
  const { resource, where, period, measure = 'count', of } = question
  const base: Question = { resource, show, where, period }
  if (show === 'table') return base
  if (show === 'number') return { ...base, measure, of }
  const fitting = show === 'bar' ? [...groups, ...dates] : show === 'line' ? dates : groups
  const groupBy = question.groupBy && fitting.includes(question.groupBy) ? question.groupBy : fitting[0]
  return { ...base, measure, of, groupBy, splitBy: show === 'pie' ? undefined : question.splitBy, unit: dates.includes(groupBy) ? question.unit : undefined }
}

function Controls({ question, info, fields, change }: { question: Question; info: Questions; fields: QuestionFields; change: (part: Partial<Question>) => void }) {
  const [isBuilding, setIsBuilding] = useState(false)
  const { columns, dates, groups } = fields
  const labelOf = (name: string) => columns.find((column) => column.name === name)?.label ?? name
  const options = (names: string[]) => names.map((name) => <option key={name} value={name}>{labelOf(name)}</option>)
  const { show, measure = 'count', period, sort } = question
  const isChart = show === 'bar' || show === 'line' || show === 'pie'
  const isTime = !!question.groupBy && dates.includes(question.groupBy)
  const where: ConditionGroup | undefined = !question.where ? undefined : 'items' in question.where ? question.where : { items: [question.where] }
  const canShow = (item: string) => item === 'line' ? dates.length > 0 : item === 'pie' ? groups.length > 0 : item === 'bar' ? groups.length + dates.length > 0 : true
  const today = new Date().toISOString().slice(0, 10)

  return (
    <>
      <div className="grid grid-cols-2 items-end gap-x-4 gap-y-3 sm:flex sm:flex-wrap">
        <Choice label={t('Records')} value={question.resource} onChange={(resource) => navigate(questionPath({ resource, show: 'table' }))}>
          {info.resources.map((item) => <option key={item.name} value={item.name}>{item.label}</option>)}
        </Choice>
        <Choice label={t('Show as')} value={show} onChange={(value) => navigate(questionPath(reshape(question, value as Question['show'], fields)))}>
          {Object.entries(shows).filter(([item]) => canShow(item)).map(([item, text]) => <option key={item} value={item}>{t(text)}</option>)}
        </Choice>
        {show !== 'table' && (
          <Choice label={t('Value')} value={measure} onChange={(value) => change({ measure: value as Measure, of: value === 'count' ? undefined : question.of ?? fields.measures[0] })}>
            {Object.entries(measures).filter(([item]) => item === 'count' || fields.measures.length > 0).map(([item, text]) => <option key={item} value={item}>{t(text)}</option>)}
          </Choice>
        )}
        {show !== 'table' && measure !== 'count' && <Choice label={t('Of')} value={question.of ?? ''} onChange={(of) => change({ of })}>{options(fields.measures)}</Choice>}
        {isChart && (
          <Choice label={t('Group by')} value={question.groupBy ?? ''} onChange={(groupBy) => change({ groupBy, unit: undefined, limit: undefined, splitBy: question.splitBy === groupBy ? undefined : question.splitBy })}>
            {options(show === 'line' ? dates : show === 'pie' ? groups : [...groups, ...dates])}
          </Choice>
        )}
        {isChart && isTime && (
          <Choice label={t('Steps')} value={question.unit ?? ''} onChange={(unit) => change({ unit: (unit || undefined) as DateUnit | undefined })}>
            <option value="">{t('Automatic')}</option>
            {Object.entries(units).map(([item, text]) => <option key={item} value={item}>{t(text)}</option>)}
          </Choice>
        )}
        {(show === 'bar' || show === 'line') && (
          <Choice label={t('Colors')} value={question.splitBy ?? ''} onChange={(splitBy) => change({ splitBy: splitBy || undefined })}>
            <option value="">{t('None')}</option>
            {options(groups.filter((name) => name !== question.groupBy))}
          </Choice>
        )}
        {show === 'table' && (
          <Choice label={t('Sort by')} value={sort?.[0]?.path ?? ''} onChange={(path) => change({ sort: path ? [{ path, descending: sort?.[0]?.descending ?? true }] : undefined })}>
            <option value="">{t('As in the list')}</option>
            {options(columns.map((column) => column.name))}
          </Choice>
        )}
        {show === 'table' && sort?.[0] && (
          <Choice label={t('Order')} value={sort[0].descending ? 'down' : 'up'} onChange={(value) => change({ sort: [{ path: sort[0].path, descending: value === 'down' }] })}>
            <option value="down">{t('Highest first')}</option>
            <option value="up">{t('Lowest first')}</option>
          </Choice>
        )}
        {(show === 'table' || (isChart && !isTime)) && (
          <Choice label={t('At most')} value={String(question.limit ?? '')} onChange={(value) => change({ limit: value ? Number(value) : undefined })}>
            <option value="">{t('Automatic')}</option>
            {[...new Set([1, 3, 5, 10, 25, 50, 100, question.limit ?? 1])].filter((count) => count <= (show === 'table' ? 100 : show === 'pie' ? 8 : 50) || count === question.limit).sort((a, b) => a - b).map((count) => <option key={count} value={count}>{formatNumber(count)}</option>)}
          </Choice>
        )}
        {dates.length > 0 && (
          <Choice label={t('Time')} value={period?.path ?? ''} onChange={(path) => change({ period: path ? { ...(period ?? { name: 'thisMonth' }), path } : undefined })}>
            <option value="">{t('Any time')}</option>
            {options(dates)}
          </Choice>
        )}
        {period && (
          <Choice label={t('Period')} value={period.name ?? 'own'} onChange={(name) => change({ period: name === 'own' ? { path: period.path, to: today } : { path: period.path, name: name as PeriodName } })}>
            {Object.entries(periods).map(([item, text]) => <option key={item} value={item}>{t(text)}</option>)}
            <option value="own">{t('Own period')}</option>
          </Choice>
        )}
        {period && !period.name && (['from', 'to'] as const).map((part) => (
          <label key={part} className="flex flex-col gap-1 text-xs text-muted">
            {part === 'from' ? t('From') : t('To')}
            <input
              type="date"
              className="field text-sm text-ink sm:w-auto"
              value={period[part] ?? ''}
              onChange={(event) => {
                const next = { ...period, [part]: event.target.value || undefined }
                if (next.from || next.to) change({ period: next })
              }}
            />
          </label>
        ))}
      </div>
      <div className="mt-4 flex flex-wrap items-center gap-2 border-t border-line pt-4">
        {where && where.items.length > 1 && <span className="text-muted">{where.any ? t('At least one is true') : t('All of these are true')}</span>}
        <ul className="contents" aria-label={t('Conditions')}>
          {where?.items.map((item, index) => (
            <li key={index} className="flex max-w-full items-center rounded-lg border border-line">
              <span className="min-w-0 py-1.5 ps-3 wrap-anywhere">{describe(item, columns)}</span>
              <button type="button" aria-label={t('Remove {name}', { name: describe(item, columns) })} onClick={() => change({ where: where.items.length > 1 ? { ...where, items: where.items.filter((_, at) => at !== index) } : undefined })} className="mx-1 flex size-7 shrink-0 items-center justify-center rounded text-muted hover:text-ink"><X aria-hidden className="size-4" /></button>
            </li>
          ))}
        </ul>
        <Button look="quiet" onClick={() => setIsBuilding(true)}>{where ? t('Change conditions') : <><Plus aria-hidden className="size-4" />{t('Condition')}</>}</Button>
      </div>
      {isBuilding && (
        <Builder
          columns={columns.filter((column) => column.type !== 'time')}
          value={where}
          onClose={() => setIsBuilding(false)}
          onApply={(next) => {
            setIsBuilding(false)
            change({ where: next })
          }}
        />
      )}
    </>
  )
}

function Choice({ label, value, onChange, children }: { label: string; value: string; onChange: (value: string) => void; children: ReactNode }) {
  return (
    <div className="flex min-w-0 max-w-full flex-col gap-1">
      <span aria-hidden className="text-xs text-muted">{label}</span>
      <Select label={label} value={value} onChange={onChange}>{children}</Select>
    </div>
  )
}

/** A condition as a short sentence. */
function describe(condition: Condition, columns: Column[]): string {
  if ('items' in condition) return condition.items.map((item) => describe(item, columns)).join(condition.any ? ` ${t('or')} ` : ` ${t('and')} `)
  const column = columns.find((item) => item.name === condition.path)
  const show = (value: unknown) => column?.choices?.find((choice) => String(choice.value) === String(value))?.label ?? (column ? formatValue(value as string, column) : String(value))
  const value = condition.operator === 'isNull' || condition.operator === 'isNotNull' ? '' : Array.isArray(condition.value) ? condition.value.map(show).join(', ') : show(condition.value)
  return `${column?.label ?? condition.path} ${t(operators[condition.operator])} ${value}`.trim()
}

function SaveDialog({ question, info, canShare, onClose }: { question: Question; info: Questions; canShare: boolean; onClose: () => void }) {
  const client = useQueryClient()
  const form = useId()
  const [name, setName] = useState('')
  const [dashboard, setDashboard] = useState('')
  const [isShared, setIsShared] = useState(false)
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const save = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    try {
      await request('POST', 'ask/saved', { name, question, dashboard: dashboard || undefined, isShared })
      await client.invalidateQueries({ queryKey: ['questions'] })
      toast(t('“{name}” was saved.', { name: name.trim() }))
      onClose()
    } catch (problem) {
      setError((problem as Error).message)
      setBusy(false)
    }
  }
  return (
    <Dialog
      title={t('Save this question')}
      onClose={onClose}
      footer={<><Button look="quiet" onClick={onClose}>{t('Cancel')}</Button><Button look="primary" type="submit" form={form} busy={busy} disabled={!name.trim()}>{t('Save')}</Button></>}
    >
      <form id={form} onSubmit={(event) => void save(event)} className="flex flex-col gap-4">
        <label className="flex flex-col gap-1.5 font-medium">
          {t('Name')}
          <input autoFocus required maxLength={100} value={name} onChange={(event) => setName(event.target.value)} aria-invalid={!!error} aria-describedby={error && `${form}-error`} className="field font-normal" />
        </label>
        {info.dashboards.length > 0 && (
          <div>
            <p aria-hidden className="mb-1.5 font-medium">{t('Show as a card on')}</p>
            <Select label={t('Show as a card on')} value={dashboard} onChange={setDashboard}>
              <option value="">{t('No dashboard')}</option>
              {info.dashboards.map((item) => <option key={item.name} value={item.name}>{item.title}</option>)}
            </Select>
          </div>
        )}
        {canShare && (
          <label className="flex items-start gap-2">
            <input type="checkbox" className="mt-0.5 size-4 shrink-0 accent-solid" checked={isShared} onChange={(event) => setIsShared(event.target.checked)} />
            <span>{t('Show it to everyone')}<span className="block text-muted">{t('Each person gets an answer with their own rights.')}</span></span>
          </label>
        )}
        {error && <p id={`${form}-error`} role="alert" className="text-danger">{error}</p>}
      </form>
    </Dialog>
  )
}
