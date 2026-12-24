import { useQuery } from '@tanstack/react-query'
import { ChevronRight } from 'lucide-react'
import { useId, useState, type KeyboardEvent } from 'react'
import { request, type RecordData, type Relation, type Schema } from '../api'
import { Link } from '../lib/router'
import { cx, t } from '../lib/text'
import { useTitle } from '../lib/title'
import { List } from '../list/List'
import { listPath, useLocalState } from '../list/state'
import { Cell } from '../ui/Cell'
import { Failure, Loading } from '../ui/parts'

export function RecordPage({ schema, id }: { schema: Schema; id: string }) {
  const source = `resources/${schema.name}/records/${encodeURIComponent(id)}`
  const { data, error, refetch } = useQuery({
    queryKey: ['record', schema.name, id],
    queryFn: ({ signal }) => request<RecordData>('GET', source, undefined, signal),
  })
  useTitle(data && `${data.title}, ${schema.pluralLabel}`)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />

  return (
    <div className="flex flex-col gap-6">
      <header>
        <nav aria-label={t('You are here')} className="mb-1 flex items-center gap-1 text-muted">
          <Link to={listPath(schema.name)} className="rounded hover:text-ink hover:underline">{schema.pluralLabel}</Link>
          <ChevronRight aria-hidden className="size-4 rtl:rotate-180" />
          <span>{schema.label}</span>
        </nav>
        <h1 className="font-heading text-2xl font-bold wrap-anywhere">{data.title}</h1>
      </header>
      <dl className="grid gap-x-8 gap-y-5 rounded-xl border border-line bg-surface p-6 sm:grid-cols-2 xl:grid-cols-3">
        {schema.entries.map((column) => (
          <div key={column.name} className={cx('min-w-0', (column.kind === 'json' || String(data.values[column.name] ?? '').length > 120) && 'col-span-full')}>
            <dt className="mb-0.5 text-xs text-muted">{column.label}</dt>
            <dd><Cell column={column} record={data} full /></dd>
          </div>
        ))}
      </dl>
      {schema.relations.length > 0 && <Relations key={id} relations={schema.relations} source={source} />}
    </div>
  )
}

function Relations({ relations, source }: { relations: Relation[]; source: string }) {
  const id = useId()
  const [active, setActive] = useState(relations[0])
  const move = (event: KeyboardEvent<HTMLDivElement>) => {
    const isRtl = getComputedStyle(event.currentTarget).direction === 'rtl'
    const step = event.key === (isRtl ? 'ArrowLeft' : 'ArrowRight') ? 1 : event.key === (isRtl ? 'ArrowRight' : 'ArrowLeft') ? -1 : 0
    if (!step) return
    const next = (relations.indexOf(active) + step + relations.length) % relations.length
    setActive(relations[next])
    ;(event.currentTarget.children[next] as HTMLElement).focus()
  }

  return (
    <section>
      <div role="tablist" aria-label={t('Linked records')} onKeyDown={move} className="mb-4 flex gap-1 overflow-x-auto overflow-y-hidden border-b border-line">
        {relations.map((relation) => (
          <button
            key={relation.name}
            type="button"
            role="tab"
            id={`${id}-${relation.name}`}
            aria-selected={relation === active}
            aria-controls={id}
            tabIndex={relation === active ? 0 : -1}
            onClick={() => setActive(relation)}
            className={cx('-mb-px border-b-2 px-3 py-2 font-medium whitespace-nowrap outline-offset-[-2px]', relation === active ? 'border-accent text-accent' : 'border-transparent text-muted hover:text-ink')}
          >
            {relation.label}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={id} aria-labelledby={`${id}-${active.name}`}>
        <RelationList key={active.name} relation={active} source={`${source}/relations/${active.name}`} />
      </div>
    </section>
  )
}

function RelationList({ relation, source }: { relation: Relation; source: string }) {
  const [state, change] = useLocalState()
  const { data, error, refetch } = useQuery({
    queryKey: ['schema', source],
    queryFn: ({ signal }) => request<Schema>('GET', source, undefined, signal),
  })
  if (error) return <Failure error={error} retry={refetch} />
  return data ? <List schema={data} source={source} state={state} change={change} opens={relation.resource} /> : <Loading />
}
