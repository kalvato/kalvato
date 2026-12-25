import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Ellipsis, Pencil, Trash2 } from 'lucide-react'
import { lazy, Suspense, useState } from 'react'
import { ActionMenu } from '../actions/Menu'
import { actionsFor, refresh, useActions } from '../actions/useActions'
import { request, type RecordData, type Relation, type Schema } from '../api'
import { FormDialog } from '../form/RecordForm'
import { useCommands } from '../lib/commands'
import { editPath, navigate } from '../lib/router'
import { t } from '../lib/text'
import { useTitle } from '../lib/title'
import { Slot } from '../plugins'
import { List } from '../list/List'
import { listPath, useLocalState } from '../list/state'
import { Cell, FileSource } from '../ui/Cell'
import { Layout } from '../ui/Layout'
import { Button, Failure, Icon, Loading } from '../ui/parts'
import { Tabs } from '../ui/Tabs'
import { toast } from '../ui/toast'
import { Comments } from './Comments'
import { Heading } from './Pages'

const History = lazy(() => import('./History'))

export function RecordPage({ schema, id }: { schema: Schema; id: string }) {
  const list = `resources/${schema.name}`
  const source = `${list}/records/${encodeURIComponent(id)}`
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [seesHistory, setSeesHistory] = useState(false)
  const { data, error, refetch } = useQuery({
    queryKey: ['record', list, id],
    queryFn: ({ signal }) => request<RecordData>('GET', source, undefined, signal),
  })
  const actions = useActions(list, (action) => {
    // The page of a record that is gone would only show an error.
    if (action.name === 'forceDelete' || action.name === 'delete') navigate(listPath(schema.name))
  })
  const edit = () => (schema.editInPanel ? setEditing(true) : navigate(editPath(schema.name, id)))
  const more = data ? [
    ...(schema.duplicate && schema.abilities.includes('create') ? [{ label: t('Duplicate'), icon: 'copy', run: () => navigate(`${schema.name}/new?copy=${encodeURIComponent(id)}`) }] : []),
    ...(schema.abilities.includes('history') ? [{ label: t('History'), icon: 'history', key: 'h', run: () => setSeesHistory(true) }] : []),
  ] : []
  const all = data ? actionsFor(schema, data, 'page') : []
  const run = (action: (typeof all)[number]) => actions.run(action, { keys: [id], count: 1 })
  const entryOf = (action: (typeof all)[number]) => ({ label: action.label, icon: action.icon, danger: action.tone === 'danger', run: () => run(action) })
  useCommands([...(data?.abilities.includes('update') ? [{ label: t('Edit'), icon: 'pencil', key: 'e', run: edit }] : []), ...more, ...all.map(entryOf)])
  useTitle(data && `${data.title}, ${schema.pluralLabel}`)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />

  const shown = all.filter((action) => schema.actions.includes(action)).slice(0, 2)
  const isDeleted = data.abilities.includes('restore') || data.abilities.includes('forceDelete')
  const entries = new Map(schema.entries.map((entry) => [entry.name, entry]))

  return (
    <div className="flex flex-col gap-6">
      <Heading schema={schema} title={data.title}>
        {shown.map((action) => (
          <Button key={action.name} onClick={() => run(action)}>{action.icon && <Icon name={action.icon} />}{action.label}</Button>
        ))}
        {data.abilities.includes('update') && (
          <Button look="primary" onClick={edit}><Pencil aria-hidden className="size-4" />{t('Edit')}</Button>
        )}
        <ActionMenu
          label={t('More')}
          button={<Ellipsis aria-hidden className="size-4" />}
          entries={[...more, ...all.filter((action) => !shown.includes(action)).map(entryOf)]}
        />
      </Heading>
      {isDeleted && (
        <p className="tone-warning flex items-center gap-3 rounded-xl border border-(--tone)/30 bg-(--tone)/8 px-4 py-3">
          <Trash2 aria-hidden className="size-4 text-(--tone)" />{t('This record is deleted.')}
        </p>
      )}
      <Slot name="record.top" resource={schema.name} record={data} />
      <FileSource value={list}>
        <Layout
          node={schema.viewLayout}
          span={(name) => {
            const entry = entries.get(name)
            const isLong = entry && (['json', 'richText', 'markdown', 'keyValue', 'blocks', 'images'].includes(entry.kind) || String(data.values[name] ?? '').length > 120)
            return isLong ? 0 : 1
          }}
          render={(name) => {
            const entry = entries.get(name)
            return entry && (
              <dl>
                <dt className="mb-0.5 text-xs text-muted">{entry.label}</dt>
                <dd><Cell column={entry} record={data} full /></dd>
              </dl>
            )
          }}
        />
      </FileSource>
      <Slot name="record.bottom" resource={schema.name} record={data} />
      {schema.relations.length > 0 && <Relations key={`relations ${id}`} relations={schema.relations} source={source} />}
      {schema.abilities.includes('comment') && !isDeleted && <Comments key={`comments ${id}`} source={source} />}
      {actions.dialog}
      {seesHistory && <Suspense><History schema={schema} source={list} id={id} title={t('History of {name}', { name: data.title })} onClose={() => setSeesHistory(false)} /></Suspense>}
      {editing && (
        <FormDialog
          side
          title={t('Edit {name}', { name: data.title })}
          target={{ source: list, id }}
          submit={t('Save')}
          onClose={() => setEditing(false)}
          send={async (body) => {
            await request('PUT', source, body)
            toast(t('Saved.'))
            setEditing(false)
            await refresh(client)
          }}
        />
      )}
    </div>
  )
}

function Relations({ relations, source }: { relations: Relation[]; source: string }) {
  const [name, setName] = useState(relations[0].name)
  const active = relations.find((relation) => relation.name === name) ?? relations[0]
  return (
    <section>
      <Tabs label={t('Linked records')} tabs={relations} active={active.name} onChange={setName}>
        <RelationList key={active.name} relation={active} source={`${source}/relations/${active.name}`} />
      </Tabs>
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
