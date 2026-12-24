import { useInfiniteQuery, useQueryClient } from '@tanstack/react-query'
import { Pencil, Trash2 } from 'lucide-react'
import { useId, useState, type ReactNode } from 'react'
import { request, type Comment, type Comments as Page } from '../api'
import { formatAgo, formatDateTime } from '../lib/format'
import { t } from '../lib/text'
import { Button, Dialog, Failure, Loading } from '../ui/parts'
import { toast } from '../ui/toast'

const longest = 4000

/** What people wrote about a record. */
export function Comments({ source }: { source: string }) {
  const client = useQueryClient()
  const heading = useId()
  const [text, setText] = useState('')
  const [editing, setEditing] = useState<{ id: string; text: string }>()
  const [removing, setRemoving] = useState<string>()
  const [busy, setBusy] = useState(false)
  const { data, error, refetch, hasNextPage, fetchNextPage, isFetchingNextPage } = useInfiniteQuery({
    queryKey: ['comments', source],
    queryFn: ({ pageParam, signal }) => request<Page>('GET', `${source}/comments${pageParam && `?before=${pageParam}`}`, undefined, signal),
    initialPageParam: '',
    getNextPageParam: (page) => page.next,
  })
  const comments = data?.pages.flatMap((page) => page.items) ?? []

  const send = async (method: 'POST' | 'PUT' | 'DELETE', path: string, body: object | undefined, done: () => void) => {
    setBusy(true)
    try {
      await request(method, `${source}/comments${path}`, body)
      done()
      await client.invalidateQueries({ queryKey: ['comments', source] })
    } catch (problem) {
      toast((problem as Error).message, 'danger')
    } finally {
      setBusy(false)
    }
  }
  const add = () => { if (text.trim()) void send('POST', '', { text }, () => setText('')) }
  const change = () => { if (editing?.text.trim()) void send('PUT', `/${editing.id}`, { text: editing.text }, () => setEditing(undefined)) }

  return (
    <section aria-labelledby={heading} className="max-w-3xl">
      <h2 id={heading} className="mb-3 font-heading text-base font-semibold">{t('Comments')}</h2>
      <form onSubmit={(event) => { event.preventDefault(); add() }} className="mb-5 flex flex-col items-start gap-2">
        <Box label={t('Write a comment')} value={text} onChange={setText} onSend={add} />
        {text.trim() && <Button type="submit" look="primary" busy={busy && !editing && !removing}>{t('Add comment')}</Button>}
      </form>
      {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : (
        <ol>
          {comments.map((comment) => (
            <li key={comment.id} className="border-t border-line py-3">
              <Head comment={comment}>
                {comment.isMine && editing?.id !== comment.id && (
                  <span className="ms-auto flex">
                    <Button look="quiet" square aria-label={t('Change this comment')} onClick={() => setEditing({ id: comment.id, text: comment.text })}><Pencil aria-hidden className="size-4" /></Button>
                    <Button look="quiet" square aria-label={t('Delete this comment')} onClick={() => setRemoving(comment.id)}><Trash2 aria-hidden className="size-4" /></Button>
                  </span>
                )}
              </Head>
              {editing?.id === comment.id ? (
                <form onSubmit={(event) => { event.preventDefault(); change() }} className="mt-1 flex flex-col items-start gap-2">
                  <Box autoFocus label={t('Change this comment')} value={editing.text} onChange={(value) => setEditing({ id: comment.id, text: value })} onSend={change} />
                  <div className="flex gap-2">
                    <Button type="submit" look="primary" busy={busy}>{t('Save')}</Button>
                    <Button look="quiet" onClick={() => setEditing(undefined)}>{t('Cancel')}</Button>
                  </div>
                </form>
              ) : <p dir="auto" className="whitespace-pre-line wrap-anywhere">{comment.text}</p>}
            </li>
          ))}
        </ol>
      )}
      {hasNextPage && <Button busy={isFetchingNextPage} onClick={() => void fetchNextPage()}>{t('Show older comments')}</Button>}
      {removing && (
        <Dialog
          title={t('Delete this comment?')}
          onClose={() => setRemoving(undefined)}
          footer={<><Button onClick={() => setRemoving(undefined)}>{t('Cancel')}</Button><Button look="danger" autoFocus busy={busy} onClick={() => void send('DELETE', `/${removing}`, undefined, () => setRemoving(undefined))}>{t('Delete')}</Button></>}
        >
          <p>{t('Nobody can bring it back.')}</p>
        </Dialog>
      )}
    </section>
  )
}

function Head({ comment, children }: { comment: Comment; children: ReactNode }) {
  return (
    <div className="flex min-h-8 flex-wrap items-center gap-x-2">
      <bdi className="font-medium">{comment.user ?? t('Unknown')}</bdi>
      <time dateTime={comment.createdAt} title={formatDateTime(comment.createdAt)} className="text-muted">{formatAgo(comment.createdAt)}</time>
      {comment.changedAt && <span title={formatDateTime(comment.changedAt)} className="text-muted">({t('changed')})</span>}
      {children}
    </div>
  )
}

function Box({ label, value, onChange, onSend, autoFocus }: { label: string; value: string; onChange: (value: string) => void; onSend: () => void; autoFocus?: boolean }) {
  return (
    <textarea
      aria-label={label}
      placeholder={label}
      autoFocus={autoFocus}
      dir="auto"
      rows={2}
      maxLength={longest}
      value={value}
      onChange={(event) => onChange(event.target.value)}
      onKeyDown={(event) => {
        if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey)) return
        event.preventDefault()
        onSend()
      }}
      className="field [field-sizing:content] w-full"
    />
  )
}
