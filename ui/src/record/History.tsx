import { useInfiniteQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRight, Undo2 } from 'lucide-react'
import { useState } from 'react'
import { refresh } from '../actions/useActions'
import { request, type Change, type ChangedField, type ChangeKind, type History as Page, type Origin, type Schema, type Tone } from '../api'
import { formatAgo, formatDateTime, formatValue } from '../lib/format'
import { navigate, recordPath } from '../lib/router'
import { t } from '../lib/text'
import { Badge, Button, Dialog, Failure, Loading, Select } from '../ui/parts'
import { toast } from '../ui/toast'

export const kinds: Record<ChangeKind, { label: string; tone: Tone }> = {
  created: { label: 'Added', tone: 'success' }, // texts
  updated: { label: 'Changed', tone: 'info' }, // texts
  deleted: { label: 'Deleted', tone: 'warning' }, // texts
  restored: { label: 'Restored', tone: 'primary' }, // texts
  removed: { label: 'Deleted forever', tone: 'danger' }, // texts
}

const origins: Record<Origin, string> = {
  panel: 'Panel', // texts
  agent: 'Agent', // texts
  question: 'Question', // texts
  system: 'App', // texts
}

/** Who changed what, and when. Without a record it shows the changes of the whole list. */
export default function History({ schema, source, id, title, onClose }: { schema: Schema; source: string; id?: string; title: string; onClose: () => void }) {
  const client = useQueryClient()
  const [kind, setKind] = useState('')
  const [origin, setOrigin] = useState('')
  const [asked, setAsked] = useState<string>()
  const [busy, setBusy] = useState(false)
  const base = id === undefined ? `${source}/history` : `${source}/records/${encodeURIComponent(id)}/history`
  const { data, error, refetch, hasNextPage, fetchNextPage, isFetchingNextPage } = useInfiniteQuery({
    queryKey: ['history', base, kind, origin],
    queryFn: ({ pageParam, signal }) => {
      const query = new URLSearchParams(Object.entries({ before: pageParam, kind, origin }).filter(([, value]) => value))
      return request<Page>('GET', `${base}?${query}`, undefined, signal)
    },
    initialPageParam: '',
    getNextPageParam: (page) => page.next,
  })
  const changes = data?.pages.flatMap((page) => page.entries) ?? []

  const restore = async (change: Change) => {
    setBusy(true)
    try {
      const { key, left } = await request<{ key: string; left: string[] }>('POST', `${base}/${change.id}/restore`, { newest: changes[0].id })
      toast(t('Restored.'))
      if (left.length) toast(t('These values stayed as they are: {names}', { names: left.join(', ') }), 'warning')
      onClose()
      await refresh(client)
      if (id === undefined) navigate(recordPath(schema.name, key))
    } catch (problem) {
      toast((problem as Error).message, 'danger')
      setAsked(undefined)
      void refetch()
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog side title={title} onClose={onClose} footer={<Button autoFocus onClick={onClose}>{t('Close')}</Button>}>
      {id === undefined && (
        <div className="mb-5 flex flex-wrap gap-2">
          <Select label={t('What happened')} value={kind} onChange={setKind}>
            <option value="">{t('Every change')}</option>
            {Object.entries(kinds).map(([name, item]) => <option key={name} value={name}>{t(item.label)}</option>)}
          </Select>
          <Select label={t('Made through')} value={origin} onChange={setOrigin}>
            <option value="">{t('Every way in')}</option>
            {Object.entries(origins).map(([name, label]) => <option key={name} value={name}>{t(label)}</option>)}
          </Select>
        </div>
      )}
      {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : (
        <>
          {changes.length === 0 && !hasNextPage && <p className="text-muted">{t('No changes are recorded yet.')}</p>}
          <ol className="flex flex-col">
            {changes.map((change) => (
              <li key={change.id} className="border-t border-line py-4 first:border-0 first:pt-0">
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                  <Badge tone={kinds[change.kind].tone}>{t(kinds[change.kind].label)}</Badge>
                  {id === undefined && <span className="font-medium wrap-anywhere">{change.title}</span>}
                  <span className="text-muted">
                    {change.user ?? t('Unknown')}
                    {change.origin !== 'panel' && `, ${t(origins[change.origin])}`}
                  </span>
                  <time dateTime={change.at} title={formatDateTime(change.at)} className="text-muted">{formatAgo(change.at)}</time>
                  {change.canRestore && asked !== change.id && (
                    <Button look="quiet" className="ms-auto" onClick={() => setAsked(change.id)}>
                      <Undo2 aria-hidden className="size-4" />{id === undefined ? t('Bring back') : t('Back to this version')}
                    </Button>
                  )}
                </div>
                {asked === change.id && (
                  <div role="group" aria-label={t('Restore')} className="mt-3 flex flex-wrap items-center gap-2 rounded-xl bg-accent/8 px-3 py-2">
                    <p className="me-auto">{id === undefined ? t('The record comes back with everything that was deleted with it.') : t('Every later change is undone. You can undo this too.')}</p>
                    <Button look="quiet" onClick={() => setAsked(undefined)}>{t('Cancel')}</Button>
                    <Button look="primary" autoFocus busy={busy} onClick={() => void restore(change)}>{t('Restore')}</Button>
                  </div>
                )}
                <Fields fields={change.fields} />
                {change.items.map((item, index) => (
                  <div key={index} className="mt-3 border-s-2 border-line ps-3">
                    <p><span className="text-muted">{item.label}: </span>{item.title} <span className="text-muted">({t(kinds[item.kind].label)})</span></p>
                    <Fields fields={item.fields} />
                  </div>
                ))}
              </li>
            ))}
          </ol>
          {hasNextPage && <Button busy={isFetchingNextPage} onClick={() => void fetchNextPage()}>{t('Show older changes')}</Button>}
        </>
      )}
    </Dialog>
  )
}

function Fields({ fields }: { fields: ChangedField[] }) {
  if (fields.length === 0) return null
  return (
    <dl className="mt-2 grid gap-x-4 gap-y-1.5 sm:grid-cols-[9rem_1fr]">
      {fields.map((field) => (
        <div key={field.name} className="contents">
          <dt className="text-muted">{field.label}</dt>
          <dd className="max-sm:mb-1">
            {field.isHidden ? <span className="text-muted">{t('Changed. The value is not kept.')}</span> : <Sides field={field} />}
          </dd>
        </div>
      ))}
    </dl>
  )
}

function Sides({ field }: { field: ChangedField }) {
  const [before, after] = [show(field, field.old), show(field, field.new)]
  return (
    <span className="wrap-anywhere">
      {before && <del className="text-muted decoration-muted/60"><span className="sr-only">{t('Before')}: </span><bdi>{before}</bdi></del>}
      {before && after && <ArrowRight aria-hidden className="mx-1.5 inline size-3.5 text-muted rtl:rotate-180" />}
      {after && <ins className="no-underline"><span className="sr-only">{t('After')}: </span><bdi>{after}</bdi></ins>}
    </span>
  )
}

/** Long texts are cut, and HTML is shown as the text that is in it. */
function show(field: ChangedField, value: ChangedField['old']) {
  let text = formatValue(value, field)
  if (field.kind === 'richText') text = new DOMParser().parseFromString(text, 'text/html').body.textContent ?? ''
  return text.length > 400 ? `${text.slice(0, 400)}…` : text
}
