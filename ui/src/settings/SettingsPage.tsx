import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { refresh } from '../actions/useActions'
import { request, type Settings } from '../api'
import { RecordForm } from '../form/RecordForm'
import { formatDateTime } from '../lib/format'
import { t } from '../lib/text'
import { useTitle } from '../lib/title'
import { Failure, Loading } from '../ui/parts'
import { toast } from '../ui/toast'

/** Settings of the app, which one class in C# describes. */
export default function SettingsPage({ name }: { name: string }) {
  const client = useQueryClient()
  const source = `settings/${encodeURIComponent(name)}`
  const [round, setRound] = useState(0)
  const { data, error, refetch } = useQuery({ queryKey: ['settings', source], queryFn: ({ signal }) => request<Settings>('GET', source, undefined, signal) })
  useTitle(data?.title)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <header>
        <h1 className="font-heading text-2xl font-semibold">{data.title}</h1>
        {data.changedAt && <p className="mt-1 text-muted">{t('Last saved by {name}, {date}', { name: `\u2068${data.changedBy || t('Unknown')}\u2069`, date: formatDateTime(data.changedAt) })}</p>}
      </header>
      <RecordForm
        key={round}
        target={{ source, id: '-' }}
        submit={t('Save')}
        send={async (body) => {
          await request('PUT', source, body)
          toast(t('Saved.'))
          // The form starts again from what is stored now.
          setRound((old) => old + 1)
          void refresh(client)
        }}
      />
    </div>
  )
}
