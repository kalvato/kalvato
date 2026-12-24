import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Copy, KeyRound, Trash2 } from 'lucide-react'
import { useId, useState, type FormEvent } from 'react'
import { ApiError, request, type AgentCalls, type Agents, type Token } from '../api'
import { formatAgo, formatDateTime } from '../lib/format'
import { Link, recordPath } from '../lib/router'
import { t } from '../lib/text'
import { useTitle } from '../lib/title'
import { Badge, Button, Dialog, Failure, Loading } from '../ui/parts'
import { toast } from '../ui/toast'

const heading = 'font-heading text-lg font-semibold'

/** Personal tokens for agents, and what agents did with them. */
export default function AgentsPage() {
  useTitle(t('Agents'))
  const client = useQueryClient()
  const [making, setMaking] = useState(false)
  const [removing, setRemoving] = useState<Token>()
  const { data, error, refetch } = useQuery({ queryKey: ['agents'], queryFn: ({ signal }) => request<Agents>('GET', 'agents', undefined, signal) })
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />

  const remove = async (token: Token) => {
    try {
      await request('DELETE', `agents/tokens/${token.id}`)
      toast(t('The token was removed.'))
    } catch (problem) {
      toast((problem as Error).message, 'danger')
    }
    setRemoving(undefined)
    await client.invalidateQueries({ queryKey: ['agents'] })
  }

  return (
    <div className="max-w-4xl">
      <h1 className="mb-2 font-heading text-2xl font-semibold">{t('Agents')}</h1>
      <p className="mb-6 max-w-prose text-muted">{t('An agent works here with your rights and never sees more than you do. Text inside records can try to mislead an agent, so let it change data only when it needs to.')}</p>
      <Copyable label={t('Address for agents')} value={data.address} />

      <section aria-labelledby="tokens" className="mt-10">
        <div className="mb-3 flex flex-wrap items-center gap-3">
          <h2 id="tokens" className={heading}>{t('Personal tokens')}</h2>
          {data.canMakeTokens && <Button look="primary" className="ms-auto" onClick={() => setMaking(true)}><KeyRound aria-hidden className="size-4" />{t('New token')}</Button>}
        </div>
        {!data.canMakeTokens && <p className="text-muted">{t('This app does not offer personal tokens. Agents can use a token of the app itself.')}</p>}
        {data.canMakeTokens && data.tokens.length === 0 && <p className="text-muted">{t('You have no tokens yet.')}</p>}
        <ul className="border-t border-line empty:hidden">
          {data.tokens.map((token) => {
            const isOver = new Date(token.expiresAt) < new Date()
            return (
              <li key={token.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 border-b border-line py-3">
                <div className="me-auto min-w-0">
                  <p className="flex flex-wrap items-center gap-2 font-medium">
                    <bdi className="wrap-anywhere">{token.name}</bdi>
                    <Badge tone={token.canWrite ? 'warning' : 'neutral'}>{token.canWrite ? t('Can change data') : t('Only reads')}</Badge>
                    {isOver && <Badge tone="danger">{t('Expired')}</Badge>}
                  </p>
                  <p className="text-muted">
                    <bdi>…{token.hint}</bdi>, {t('works until {date}', { date: formatDateTime(token.expiresAt) })}, {token.usedAt ? t('last used {time}', { time: formatAgo(token.usedAt) }) : t('never used')}
                  </p>
                </div>
                <Button look="quiet" square aria-label={t('Remove {name}', { name: token.name })} onClick={() => setRemoving(token)}><Trash2 aria-hidden className="size-4" /></Button>
              </li>
            )
          })}
        </ul>
      </section>

      <Activity />
      {making && <NewToken data={data} onClose={() => { setMaking(false); void client.invalidateQueries({ queryKey: ['agents'] }) }} />}
      {removing && (
        <Dialog
          title={t('Remove this token?')}
          onClose={() => setRemoving(undefined)}
          footer={<><Button onClick={() => setRemoving(undefined)}>{t('Cancel')}</Button><Button look="danger" autoFocus onClick={() => void remove(removing)}>{t('Remove')}</Button></>}
        >
          <p>{t('Agents that use “{name}” stop working at once.', { name: removing.name })}</p>
        </Dialog>
      )}
    </div>
  )
}

function NewToken({ data, onClose }: { data: Agents; onClose: () => void }) {
  const form = useId()
  const [name, setName] = useState('')
  const [days, setDays] = useState(Math.min(30, data.longest))
  const [canWrite, setCanWrite] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<ApiError>()
  const [secret, setSecret] = useState<string>()

  const send = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    try {
      setSecret((await request<{ secret: string }>('POST', 'agents/tokens', { name, days, canWrite })).secret)
    } catch (problem) {
      setError(problem as ApiError)
    } finally {
      setBusy(false)
    }
  }

  if (secret) {
    return (
      <Dialog title={t('Copy your token now')} onClose={onClose} footer={<Button look="primary" onClick={onClose}>{t('Done')}</Button>}>
        <p className="mb-4">{t('This is the only time that you can see it. Whoever has it can act as you, so keep it like a password.')}</p>
        <Copyable label={t('Token')} value={secret} />
        <p className="mt-5 mb-1.5 text-muted">{t('Most agents take a setting like this:')}</p>
        <Copyable block label={t('Setting')} value={JSON.stringify({ mcpServers: { panel: { type: 'http', url: data.address, headers: { Authorization: `Bearer ${secret}` } } } }, null, 2)} />
      </Dialog>
    )
  }
  const problem = error?.errors?.name?.[0]
  const choices = [...new Set([7, 30, 90, 365].filter((item) => item < data.longest).concat(data.longest))]
  return (
    <Dialog
      title={t('New token')}
      onClose={onClose}
      footer={<><Button onClick={onClose}>{t('Cancel')}</Button><Button look="primary" type="submit" form={form} busy={busy}>{t('Create')}</Button></>}
    >
      <form id={form} noValidate onSubmit={(event) => void send(event)} className="flex flex-col gap-4">
        {error && !error.errors && <p role="alert" className="text-danger">{error.message}</p>}
        <div>
          <label htmlFor={`${form}-name`} className="mb-1.5 block font-medium">{t('Name')}</label>
          <input id={`${form}-name`} autoFocus value={name} maxLength={100} onChange={(event) => setName(event.target.value)} aria-invalid={!!problem} aria-describedby={`${form}-help`} className="field w-full" />
          <p id={`${form}-help`} className={problem ? 'mt-1 text-danger' : 'mt-1 text-muted'}>{problem ?? t('For example the name of the agent and the computer.')}</p>
        </div>
        <div>
          <label htmlFor={`${form}-days`} className="mb-1.5 block font-medium">{t('Works for')}</label>
          <select id={`${form}-days`} value={days} onChange={(event) => setDays(Number(event.target.value))} className="field w-full">
            {choices.map((item) => <option key={item} value={item}>{t('{count} days', { count: item })}</option>)}
          </select>
        </div>
        <label className="flex items-start gap-2.5">
          <input type="checkbox" checked={canWrite} onChange={(event) => setCanWrite(event.target.checked)} className="mt-0.5 size-4 shrink-0 accent-solid" />
          <span>{t('It may change data')}<span className="block text-muted">{t('Only where you may do so yourself and where this app lets agents write.')}</span></span>
        </label>
      </form>
    </Dialog>
  )
}

function Activity() {
  const { data, error, refetch, hasNextPage, fetchNextPage, isFetchingNextPage } = useInfiniteQuery({
    queryKey: ['agents', 'calls'],
    queryFn: ({ pageParam, signal }) => request<AgentCalls>('GET', `agents/calls?before=${pageParam}`, undefined, signal),
    initialPageParam: '',
    getNextPageParam: (page) => page.next,
  })
  const calls = data?.pages.flatMap((page) => page.calls) ?? []
  const isEverybody = data?.pages[0].isEverybody
  return (
    <section aria-labelledby="activity" className="mt-10">
      <h2 id="activity" className={heading}>{t('Activity')}</h2>
      <p className="mb-3 text-muted">{isEverybody ? t('What the agents of all users did.') : t('What your agents did.')}</p>
      {error ? <Failure error={error} retry={refetch} /> : !data ? <Loading /> : calls.length === 0 ? <p className="text-muted">{t('No agent has been here yet.')}</p> : (
        <ol className="border-t border-line">
          {calls.map((call) => (
            <li key={call.id} className="border-b border-line py-2.5">
              <p className="flex flex-wrap items-center gap-x-3 gap-y-1">
                <code className="font-medium" dir="ltr">{call.tool}</code>
                {call.resource && (call.key && call.resourceLabel && call.tool !== 'delete_record'
                  ? <Link to={recordPath(call.resource, call.key)} className="text-accent hover:underline"><bdi>{call.resourceLabel}, {call.key}</bdi></Link>
                  : <bdi>{call.resourceLabel ?? call.resource}{call.key && `, ${call.key}`}</bdi>)}
                {call.state === 'failed' && <Badge tone="danger">{t('Failed')}</Badge>}
                <span className="text-muted">{[isEverybody && call.user, call.token].filter(Boolean).join(', ')}</span>
                <time dateTime={call.createdAt} title={formatDateTime(call.createdAt)} className="ms-auto text-muted">{formatAgo(call.createdAt)}</time>
              </p>
              {(call.message || call.details) && <p dir="auto" className="mt-0.5 line-clamp-2 text-muted wrap-anywhere">{call.message ?? call.details}</p>}
            </li>
          ))}
        </ol>
      )}
      {hasNextPage && <Button className="mt-4" busy={isFetchingNextPage} onClick={() => void fetchNextPage()}>{t('Show more')}</Button>}
    </section>
  )
}

function Copyable({ label, value, block = false }: { label: string; value: string; block?: boolean }) {
  const id = useId()
  const [done, setDone] = useState(false)
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value)
      setDone(true)
      setTimeout(() => setDone(false), 2000)
    } catch {
      // The browser only allows this on a secure address. The text can still be selected.
      toast(t('Select the text and copy it yourself.'), 'warning')
    }
  }
  return (
    <div>
      <p id={id} className={block ? 'sr-only' : 'mb-1.5 font-medium'}>{label}</p>
      <div className="flex items-start gap-2">
        <pre role="region" tabIndex={0} aria-labelledby={id} dir="ltr" className="min-w-0 flex-1 overflow-x-auto rounded-lg border border-line bg-side px-3 py-2 font-mono text-xs leading-5 select-all">{value}</pre>
        <Button square aria-label={t('Copy: {name}', { name: label })} onClick={() => void copy()}>{done ? <Check aria-hidden className="size-4" /> : <Copy aria-hidden className="size-4" />}</Button>
      </div>
      <p role="status" className="sr-only">{done && t('Copied')}</p>
    </div>
  )
}
