import { useQueryClient, type QueryClient } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { request, type Action, type BulkResult, type RecordData, type Schema, type Values } from '../api'
import { FormDialog } from '../form/RecordForm'
import { navigate } from '../lib/router'
import { t } from '../lib/text'
import { Button, Dialog } from '../ui/parts'
import { toast } from '../ui/toast'

/** The records that something runs on: some keys, or every record of a list. */
export type Selection = { keys?: string[]; all?: object; count: number }

/** Loads everything on the page again. An open form keeps what was typed. */
export const refresh = (client: QueryClient) => client.invalidateQueries({ predicate: (query) => query.queryKey[0] !== 'form' })

const built = (name: string, label: string, icon: string, confirm: string | undefined, tone: Action['tone'] = 'danger'): Action =>
  ({ name, label: t(label), icon, tone, places: [], confirm: confirm && t(confirm), hasForm: false })

/** What every list can do, next to the actions written in C#. */
export const standard = {
  delete: built('delete', 'Delete', 'trash-2', 'This cannot be undone.'), // texts
  trash: built('delete', 'Delete', 'trash-2', 'You can restore it later from the deleted records.'), // texts
  restore: built('restore', 'Restore', 'undo-2', undefined, 'neutral'), // texts
  forceDelete: built('forceDelete', 'Delete forever', 'trash-2', 'This cannot be undone.'), // texts
  detach: built('detach', 'Detach', 'unlink', 'The record itself stays. Only the link to it is removed.'), // texts
}
const standards = new Set<Action>(Object.values(standard))

/** Everything that this person can do with one record from a menu. */
export function actionsFor(schema: Schema, record: RecordData, place: 'row' | 'page'): Action[] {
  const can = (name: string) => record.abilities.includes(name)
  return [
    ...schema.actions.filter((action) => action.places.includes(place) && can(`action:${action.name}`)),
    ...(place === 'row' && schema.attach ? [standard.detach] : []),
    ...(can('restore') ? [standard.restore] : []),
    ...(can('delete') ? [schema.keepsDeleted ? standard.trash : standard.delete] : []),
    ...(can('forceDelete') ? [standard.forceDelete] : []),
  ]
}

/** Runs actions. Asks first, or shows the form of the action, when it has one. */
export function useActions(source: string, onDone?: (action: Action, result: BulkResult) => void) {
  const client = useQueryClient()
  const [open, setOpen] = useState<{ action: Action; selection: Selection }>()

  const send = async (action: Action, { keys, all }: Selection, values?: Values) => {
    const path = standards.has(action) ? action.name : `actions/${encodeURIComponent(action.name)}`
    const result = await request<BulkResult>('POST', `${source}/${path}`, { keys, all, values })
    report(action, result)
    onDone?.(action, result)
    await refresh(client)
  }

  const run = (action: Action, selection: Selection) => {
    if (action.confirm || action.hasForm) setOpen({ action, selection })
    else send(action, selection).catch((error: Error) => toast(error.message, 'danger'))
  }

  const close = () => setOpen(undefined)
  let dialog: ReactNode = null
  if (open) {
    const { action, selection } = open
    const title = selection.count > 1 ? t('{action}: {count} records', { action: action.label, count: selection.count }) : action.label
    const look = action.tone === 'danger' ? 'danger' : 'primary'
    dialog = action.hasForm ? (
      <FormDialog
        title={title}
        intro={action.confirm}
        target={{ source, action: action.name, id: selection.keys?.length === 1 ? selection.keys[0] : undefined }}
        submit={action.label}
        look={look}
        onClose={close}
        send={async ({ values }) => {
          await send(action, selection, values)
          close()
        }}
      />
    ) : <Confirm title={title} text={action.confirm!} submit={action.label} look={look} onClose={close} run={() => send(action, selection)} />
  }
  return { run, dialog }
}

function Confirm({ title, text, submit, look, onClose, run }: { title: string; text: string; submit: string; look: 'primary' | 'danger'; onClose: () => void; run: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const start = async () => {
    setBusy(true)
    setError(undefined)
    try {
      await run()
      onClose()
    } catch (problem) {
      setError((problem as Error).message)
      setBusy(false)
    }
  }
  return (
    <Dialog
      title={title}
      onClose={onClose}
      footer={(
        <>
          <Button look="quiet" autoFocus onClick={onClose}>{t('Cancel')}</Button>
          <Button look={look} busy={busy} onClick={() => void start()}>{submit}</Button>
        </>
      )}
    >
      <p>{text}</p>
      {error && <p role="alert" className="mt-3 text-danger">{error}</p>}
    </Dialog>
  )
}

function report(action: Action, { changed, skipped, result }: BulkResult) {
  if (result?.file) download(result.file)
  if (result?.message) toast(result.message, result.tone)
  else if (!result?.file && !result?.open) {
    if (changed) toast(changed === 1 ? t('{action}: done.', { action: action.label }) : t('{action}: {count} records.', { action: action.label, count: changed }))
    else if (!skipped) toast(t('{action}: done.', { action: action.label }))
  }
  if (skipped) toast(t('{count} records were left out, because you cannot do this with them.', { count: skipped }), 'warning')
  if (result?.open) {
    if (/^(https?:|\/)/.test(result.open)) location.assign(result.open)
    else navigate(result.open)
  }
}

function download({ name, contentType, content }: { name: string; contentType: string; content: string }) {
  const url = URL.createObjectURL(new Blob([Uint8Array.from(atob(content), (letter) => letter.charCodeAt(0))], { type: contentType }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 10_000)
}
