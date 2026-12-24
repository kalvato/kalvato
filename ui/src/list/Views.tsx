import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Bookmark, Users, X } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { request, type Meta, type SavedView, type Schema } from '../api'
import { cx, t } from '../lib/text'
import { Button, Dialog, Popover } from '../ui/parts'
import { toast } from '../ui/toast'
import { readState, writeState, type ListState } from './state'

/** Searches, filters and orders that people saved for this list. */
export function Views({ schema, state, change }: { schema: Schema; state: ListState; change: (state: Partial<ListState>) => void }) {
  const client = useQueryClient()
  const meta = client.getQueryData<Meta>(['meta'])
  const source = `resources/${schema.name}/views`
  const { data = [] } = useQuery({ queryKey: ['views', schema.name], queryFn: ({ signal }) => request<SavedView[]>('GET', source, undefined, signal), enabled: !!meta?.keepsData })
  const [isSaving, setIsSaving] = useState(false)
  if (!meta?.keepsData) return null

  const now = writeState({ ...state, page: 1 })
  const current = data.find((view) => view.state === now)
  const open = (view: SavedView) => {
    const next = readState(new URLSearchParams(view.state))
    change({ ...next, sort: next.sort, groupBy: next.groupBy, where: next.where, pageSize: next.pageSize, trashed: next.trashed, tab: next.tab, view: next.view, day: next.day })
  }
  const remove = async (view: SavedView) => {
    try {
      await request('DELETE', `${source}/${view.id}`)
      await client.invalidateQueries({ queryKey: ['views', schema.name] })
    } catch (error) {
      toast((error as Error).message, 'danger')
    }
  }

  return (
    <>
      <Popover label={t('Saved views')} square={!current} align="end" button={<><Bookmark aria-hidden className={cx('size-4', current && 'fill-current')} />{current && <span className="max-w-40 truncate">{current.name}</span>}</>}>
        {(close) => (
          <div className="w-72 p-1.5">
            {data.length === 0 && <p className="px-2.5 py-2 text-muted">{t('Search, filter or sort the list, then save it here to open it again with one click.')}</p>}
            <ul>
              {data.map((view) => (
                <li key={view.id} className="flex items-center rounded-md hover:bg-hover">
                  <button type="button" aria-current={view === current || undefined} onClick={() => { close(); open(view) }} className={cx('flex min-h-9 min-w-0 flex-1 items-center gap-2 px-2.5 text-start outline-offset-[-2px]', view === current && 'font-medium')}>
                    <span className="truncate">{view.name}</span>
                    {view.isShared && <Users aria-label={t('Shared')} className="size-3.5 shrink-0 text-muted" />}
                  </button>
                  {view.isMine && (
                    <button type="button" aria-label={t('Remove {name}', { name: view.name })} onClick={() => void remove(view)} className="me-1 flex size-7 items-center justify-center rounded text-muted hover:text-ink"><X aria-hidden className="size-4" /></button>
                  )}
                </li>
              ))}
            </ul>
            <div className={cx(data.length > 0 && 'mt-1.5 border-t border-line pt-1.5')}>
              <Button look="quiet" className="w-full justify-start! px-2.5!" disabled={!now || !!current} onClick={() => { close(); setIsSaving(true) }}>{t('Save this view')}</Button>
            </div>
          </div>
        )}
      </Popover>
      {isSaving && <SaveDialog source={source} state={now} canShare={meta.canShareViews} onClose={() => setIsSaving(false)} onSaved={() => client.invalidateQueries({ queryKey: ['views', schema.name] })} />}
    </>
  )
}

function SaveDialog({ source, state, canShare, onClose, onSaved }: { source: string; state: string; canShare: boolean; onClose: () => void; onSaved: () => Promise<void> }) {
  const [name, setName] = useState('')
  const [isShared, setIsShared] = useState(false)
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const save = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    try {
      await request('POST', source, { name, state, isShared })
      await onSaved()
      onClose()
    } catch (problem) {
      setError((problem as Error).message)
      setBusy(false)
    }
  }
  return (
    <Dialog
      title={t('Save this view')}
      onClose={onClose}
      footer={<><Button look="quiet" onClick={onClose}>{t('Cancel')}</Button><Button look="primary" type="submit" form="save-view" busy={busy} disabled={!name.trim()}>{t('Save')}</Button></>}
    >
      <form id="save-view" onSubmit={save} className="flex flex-col gap-4">
        <label className="flex flex-col gap-1.5 font-medium">
          {t('Name')}
          <input autoFocus required maxLength={100} value={name} onChange={(event) => setName(event.target.value)} aria-invalid={!!error} aria-describedby={error && 'view-error'} className="field font-normal" />
        </label>
        {canShare && (
          <label className="flex items-center gap-2">
            <input type="checkbox" className="size-4 accent-solid" checked={isShared} onChange={(event) => setIsShared(event.target.checked)} />
            {t('Show it to everyone who can open this list')}
          </label>
        )}
        {error && <p id="view-error" role="alert" className="text-danger">{error}</p>}
      </form>
    </Dialog>
  )
}
