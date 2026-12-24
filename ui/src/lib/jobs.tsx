import { Download, LoaderCircle, X } from 'lucide-react'
import { useSyncExternalStore } from 'react'
import { address, request, type Job } from '../api'
import { Button, buttonClass } from '../ui/parts'
import { toast } from '../ui/toast'
import { formatNumber } from './format'
import { t } from './text'

type Tracked = Job & { onDone?: (job: Job) => void }

let jobs: Tracked[] = []
const listeners = new Set<() => void>()
const update = (list: Tracked[]) => {
  jobs = list
  listeners.forEach((listener) => listener())
}
const forget = (id: string) => update(jobs.filter((job) => job.id !== id))
const isBusy = (job: Job) => job.state === 'waiting' || job.state === 'running'

/** Shows how far a job is, on every page, and starts the download when a file is ready. */
export function follow(job: Job, onDone?: (job: Job) => void) {
  update([...jobs, { ...job, onDone }])
  void watch(job)
}

async function watch(job: Job) {
  let problems = 0
  while (isBusy(job)) {
    await new Promise((resolve) => setTimeout(resolve, 1000))
    if (!jobs.some((item) => item.id === job.id)) return
    try {
      job = await request<Job>('GET', `jobs/${job.id}`)
      problems = 0
    } catch (error) {
      // A short break in the connection is not the end of the job.
      if (++problems < 10) continue
      job = { ...job, state: 'failed', message: (error as Error).message }
    }
    update(jobs.map((item) => (item.id === job.id ? { ...item, ...job } : item)))
  }
  const tracked = jobs.find((item) => item.id === job.id)
  tracked?.onDone?.(job)
  if (job.state === 'failed') toast(`${job.title}: ${job.message}`, 'danger')
  if (job.state === 'done' && job.fileName) location.assign(address(`api/jobs/${job.id}/file`))
  // Rows that were not saved need a decision, so that message stays.
  if (!job.problemsName) {
    forget(job.id)
    if (job.state === 'done' && !job.fileName) toast(t('{count} records saved.', { count: formatNumber(job.done) }))
  }
}

async function stop(job: Job) {
  forget(job.id)
  try {
    const result = await request<Job>('DELETE', `jobs/${job.id}`)
    toast(t('{name} stopped.', { name: job.title }) + (result.done && !result.fileName ? ' ' + t('Rows that were already saved are kept.') : ''), 'info')
  } catch (error) {
    toast((error as Error).message, 'danger')
  }
}

export function Jobs() {
  const list = useSyncExternalStore((listener) => {
    listeners.add(listener)
    return () => listeners.delete(listener)
  }, () => jobs)
  return list.map((job) => {
    const finished = job.done + job.failed
    return (
      <section key={job.id} aria-label={job.title} className="pointer-events-auto w-full max-w-sm rounded-xl border border-line bg-raised p-4 shadow-xl">
        <div className="flex items-center gap-3">
          {isBusy(job) && <LoaderCircle aria-hidden className="size-4 animate-spin text-accent" />}
          <h2 className="font-medium">{job.title}</h2>
          {isBusy(job)
            ? <Button look="quiet" className="-my-2 ms-auto" onClick={() => void stop(job)}>{t('Stop')}</Button>
            : <Button look="quiet" square className="-my-2 -me-2 ms-auto" aria-label={t('Close message')} onClick={() => forget(job.id)}><X aria-hidden className="size-4" /></Button>}
        </div>
        {isBusy(job) && !!job.total && <progress aria-label={job.title} value={finished} max={job.total} className="mt-2 block h-1.5 w-full accent-solid" />}
        <p className="mt-1 text-muted">
          {isBusy(job)
            ? finished ? (job.total ? t('{count} of {total} rows', { count: formatNumber(finished), total: formatNumber(job.total) }) : t('{count} rows', { count: formatNumber(finished) })) : t('Waiting to start')
            : t('{count} saved, {failed} not saved. The file says what is wrong with each of those rows. Correct them there and import the file again.', { count: formatNumber(job.done), failed: formatNumber(job.failed) })}
        </p>
        {!isBusy(job) && job.problemsName && (
          <a href={address(`api/jobs/${job.id}/file?problems`)} download className={buttonClass('plain') + ' mt-3'}><Download aria-hidden className="size-4" />{t('Download these rows')}</a>
        )}
      </section>
    )
  })
}
