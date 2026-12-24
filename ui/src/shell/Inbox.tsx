import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Bell, Megaphone, X } from 'lucide-react'
import { useId, useState } from 'react'
import { request, type InboxData } from '../api'
import { formatAgo } from '../lib/format'
import { navigate } from '../lib/router'
import { cx, t } from '../lib/text'
import { Button, Dialog, Icon, Popover } from '../ui/parts'
import { toast } from '../ui/toast'

const icons = { success: 'circle-check', danger: 'circle-x', warning: 'triangle-alert', info: 'info', neutral: 'info', primary: 'info' }

/** Messages that the app sent to this person. */
export function Inbox({ canAnnounce }: { canAnnounce: boolean }) {
  const [isWriting, setIsWriting] = useState(false)
  const client = useQueryClient()
  const { data } = useQuery({ queryKey: ['inbox'], queryFn: ({ signal }) => request<InboxData>('GET', 'inbox', undefined, signal), refetchInterval: 60_000 })
  const unread = data?.unread ?? 0
  const change = async (id?: string, remove = false) => {
    try {
      client.setQueryData(['inbox'], await request<InboxData>('POST', 'inbox', { id, remove }))
    } catch (error) {
      toast((error as Error).message, 'danger')
    }
  }
  const open = (id: string, isRead: boolean, link: string | undefined, close: () => void) => {
    if (!isRead) void change(id)
    if (!link) return
    close()
    if (/^https?:|^\//.test(link)) location.assign(link)
    else navigate(link)
  }

  return (
    <>
    <Popover
      square
      look="quiet"
      label={unread ? t('Messages, {count} unread', { count: unread }) : t('Messages')}
      button={(
        <span className="relative">
          <Bell aria-hidden className="size-4" />
          {unread > 0 && <span aria-hidden className="absolute -end-1 -top-1 size-2 rounded-full bg-accent ring-2 ring-side" />}
        </span>
      )}
    >
      {(close) => (
        <div className="w-88 max-w-[calc(100vw-1rem)]">
          <div className="flex min-h-12 items-center gap-2 border-b border-line ps-4 pe-2">
            <h2 className="font-heading font-semibold">{t('Messages')}</h2>
            {unread > 0 && <Button look="quiet" className="ms-auto" onClick={() => void change()}>{t('Mark all as read')}</Button>}
            {unread === 0 && !!data?.items.length && <Button look="quiet" className="ms-auto" onClick={() => void change(undefined, true)}>{t('Remove all')}</Button>}
          </div>
          {!data?.items.length ? <p className="p-8 text-center text-muted">{t('No messages.')}</p> : (
            <ul>
              {data.items.map((item) => (
                <li key={item.id} className={cx('group relative flex border-b border-line last:border-0', !item.isRead && 'bg-accent/6')}>
                  <button type="button" onClick={() => open(item.id, item.isRead, item.link, close)} className="flex min-w-0 flex-1 gap-3 py-3 ps-4 pe-10 text-start outline-offset-[-2px] hover:bg-hover">
                    <span className={`tone-${item.tone} mt-0.5 text-(--tone)`}><Icon name={item.icon ?? icons[item.tone]} /></span>
                    <span className="min-w-0 flex-1">
                      <span className={cx('block wrap-anywhere', !item.isRead && 'font-medium')}>{item.title}{!item.isRead && <span className="sr-only">, {t('unread')}</span>}</span>
                      {item.body && <span className="block wrap-anywhere text-muted">{item.body}</span>}
                      <span className="block text-xs text-muted">{formatAgo(item.createdAt)}</span>
                    </span>
                  </button>
                  <button type="button" aria-label={t('Remove {name}', { name: item.title })} onClick={() => void change(item.id, true)} className="absolute end-2 top-2.5 flex size-6 items-center justify-center rounded text-muted hover:bg-hover hover:text-ink">
                    <X aria-hidden className="size-4" />
                  </button>
                </li>
              ))}
            </ul>
          )}
          {canAnnounce && (
            <div className="border-t border-line p-2">
              <Button look="quiet" className="w-full justify-start" onClick={() => { close(); setIsWriting(true) }}><Megaphone aria-hidden className="size-4" />{t('Write to everyone')}</Button>
            </div>
          )}
        </div>
      )}
    </Popover>
    {isWriting && <Announce onClose={() => setIsWriting(false)} onSent={(inbox) => client.setQueryData(['inbox'], inbox)} />}
    </>
  )
}

function Announce({ onClose, onSent }: { onClose: () => void; onSent: (inbox: InboxData) => void }) {
  const form = useId()
  const [title, setTitle] = useState('')
  const [body, setBody] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const send = async () => {
    if (!title.trim()) {
      setError(t('This field is required.'))
      document.getElementById(`${form}-title`)?.focus()
      return
    }
    setBusy(true)
    try {
      onSent(await request<InboxData>('POST', 'inbox/everyone', { title, body }))
      toast(t('Sent to everyone.'))
      onClose()
    } catch (problem) {
      setError((problem as Error).message)
      setBusy(false)
    }
  }
  return (
    <Dialog
      title={t('Write to everyone')}
      onClose={onClose}
      footer={<><Button onClick={onClose}>{t('Cancel')}</Button><Button look="primary" type="submit" form={form} busy={busy}>{t('Send to everyone')}</Button></>}
    >
      <form id={form} noValidate onSubmit={(event) => { event.preventDefault(); void send() }} className="flex flex-col gap-4">
        <p className="text-muted">{t('Everyone who uses this panel finds the message in their inbox for 30 days.')}</p>
        <div>
          <label htmlFor={`${form}-title`} className="mb-1.5 block font-medium">{t('Title')}</label>
          <input id={`${form}-title`} autoFocus dir="auto" value={title} maxLength={200} onChange={(event) => { setTitle(event.target.value); setError(undefined) }} aria-invalid={!!error} aria-describedby={error && `${form}-error`} className="field w-full" />
          {error && <p id={`${form}-error`} role="alert" className="mt-1 text-danger">{error}</p>}
        </div>
        <div>
          <label htmlFor={`${form}-body`} className="mb-1.5 block font-medium">{t('Message')}</label>
          <textarea id={`${form}-body`} dir="auto" rows={4} value={body} maxLength={4000} onChange={(event) => setBody(event.target.value)} className="field [field-sizing:content] w-full" />
        </div>
      </form>
    </Dialog>
  )
}
