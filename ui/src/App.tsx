import { useQuery } from '@tanstack/react-query'
import mark from '../../assets/brand/kalvato-mark.svg'
import { getMeta } from './api'

export function App() {
  const { data, error, refetch, isFetching } = useQuery({
    queryKey: ['meta'],
    queryFn: ({ signal }) => getMeta(signal),
    retry: 1,
  })

  return (
    <div className="flex min-h-dvh flex-col">
      <header className="flex items-center gap-3 border-b border-line ps-6 pe-6 pt-4 pb-4">
        <img src={mark} alt="" className="h-7 w-auto" />
        <h1 className="font-heading text-lg font-bold">{data?.name ?? 'Kalvato'}</h1>
      </header>
      <main className="flex-1 p-6" aria-live="polite">
        {error ? (
          <div>
            <p className="text-danger">Could not reach the panel. {error.message}</p>
            <button
              type="button"
              onClick={() => refetch()}
              disabled={isFetching}
              className="mt-4 rounded-md bg-solid px-4 py-2 font-medium text-white hover:bg-[var(--kv-indigo)]"
            >
              Try again
            </button>
          </div>
        ) : (
          <dl className="grid max-w-sm grid-cols-[auto_1fr] gap-x-8 gap-y-3">
            <dt className="text-muted">Status</dt>
            <dd className={data ? 'text-ok' : 'text-muted'}>{data ? data.status : 'Connecting'}</dd>
            <dt className="text-muted">Version</dt>
            <dd>{data?.version ?? ''}</dd>
          </dl>
        )}
      </main>
    </div>
  )
}
