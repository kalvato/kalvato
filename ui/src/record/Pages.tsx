import { useQuery, useQueryClient } from '@tanstack/react-query'
import { ChevronRight } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { refresh } from '../actions/useActions'
import { request, type ListData, type RecordData, type Schema, type Values } from '../api'
import { RecordForm } from '../form/RecordForm'
import { Link, navigate, recordPath, useRoute } from '../lib/router'
import { inside, t } from '../lib/text'
import { useTitle } from '../lib/title'
import { listPath } from '../list/state'
import { Failure, Loading } from '../ui/parts'
import { toast } from '../ui/toast'
import { RecordPage } from './RecordPage'

export function Heading({ schema, trail, title, children }: { schema: Schema; trail?: ReactNode; title: ReactNode; children?: ReactNode }) {
  return (
    <header className="flex flex-wrap items-end gap-x-6 gap-y-3">
      <div className="min-w-0">
        <nav aria-label={t('You are here')} className="mb-1 flex items-center gap-1 text-muted">
          <Link to={listPath(schema.name)} className="rounded hover:text-ink hover:underline">{schema.pluralLabel}</Link>
          <ChevronRight aria-hidden className="size-4 rtl:rotate-180" />
          {trail ?? <span>{schema.label}</span>}
        </nav>
        <h1 className="font-heading text-2xl font-semibold wrap-anywhere">{title}</h1>
      </div>
      {children && <div className="ms-auto flex flex-wrap gap-2">{children}</div>}
    </header>
  )
}

export function NewPage({ schema }: { schema: Schema }) {
  const client = useQueryClient()
  const { query } = useRoute()
  const [round, setRound] = useState(0)
  const source = `resources/${schema.name}`
  const title = t('New {name}', { name: inside(schema.label) })
  useTitle(title)
  const add = async (body: { values: Values }) => {
    const { key } = await request<{ key: string }>('POST', `${source}/records`, body)
    toast(t('{name} added.', { name: schema.label }))
    void refresh(client)
    return key
  }
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <Heading schema={schema} title={title} />
      <RecordForm
        key={round}
        target={{ source, copyOf: round === 0 ? query.get('copy') ?? undefined : undefined }}
        submit={t('Create')}
        send={async (body) => navigate(recordPath(schema.name, await add(body)))}
        extra={schema.single ? undefined : { label: t('Create and add another'), send: async (body) => { await add(body); setRound((old) => old + 1) } }}
        onCancel={() => navigate(listPath(schema.name))}
      />
    </div>
  )
}

export function EditPage({ schema, id }: { schema: Schema; id: string }) {
  const client = useQueryClient()
  const source = `resources/${schema.name}`
  const { data, error, refetch } = useQuery({
    queryKey: ['record', source, id],
    queryFn: ({ signal }) => request<RecordData>('GET', `${source}/records/${encodeURIComponent(id)}`, undefined, signal),
  })
  const title = data && t('Edit {name}', { name: data.title })
  useTitle(title)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <Heading schema={schema} title={title} trail={<Link to={recordPath(schema.name, id)} className="truncate rounded hover:text-ink hover:underline">{data.title}</Link>} />
      <RecordForm
        target={{ source, id }}
        submit={t('Save')}
        send={async (body) => {
          const { key } = await request<{ key: string }>('PUT', `${source}/records/${encodeURIComponent(id)}`, body)
          toast(t('Saved.'))
          void refresh(client)
          navigate(recordPath(schema.name, key))
        }}
        onCancel={() => navigate(recordPath(schema.name, id))}
      />
    </div>
  )
}

/** A table that holds one record, such as the settings of a company. */
export function SinglePage({ schema }: { schema: Schema }) {
  const source = `resources/${schema.name}`
  const { data, error, refetch } = useQuery({
    queryKey: ['list', source, 'single'],
    queryFn: ({ signal }) => request<ListData>('POST', `${source}/list`, { page: 1, pageSize: 1 }, signal),
  })
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  if (data.rows[0]) return <RecordPage schema={schema} id={data.rows[0].key} />
  return schema.abilities.includes('create') ? <NewPage schema={schema} /> : <p className="text-muted">{t('There is nothing here yet.')}</p>
}
