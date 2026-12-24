import { FileUp } from 'lucide-react'
import { useRef, useState, type DragEvent } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { refresh } from '../actions/useActions'
import { request, type ImportPlan, type Job, type Schema } from '../api'
import { formatNumber } from '../lib/format'
import { follow } from '../lib/jobs'
import { cx, inside, t } from '../lib/text'
import { Button, Dialog, Select } from '../ui/parts'

/** Uploads a file, asks which column goes where, and starts the import. */
export default function ImportDialog({ schema, source, onClose }: { schema: Schema; source: string; onClose: () => void }) {
  const client = useQueryClient()
  const input = useRef<HTMLInputElement>(null)
  const [upload, setUpload] = useState<{ file: string; name: string; plan: ImportPlan }>()
  const [mapping, setMapping] = useState<Record<string, number>>({})
  const [matchBy, setMatchBy] = useState('')
  const [dates, setDates] = useState<ImportPlan['dates']>('yearFirst')
  const [decimalComma, setDecimalComma] = useState(false)
  const [busy, setBusy] = useState(false)
  const [isOver, setIsOver] = useState(false)
  const [error, setError] = useState<string>()

  const attempt = async (work: () => Promise<void>) => {
    setBusy(true)
    setError(undefined)
    try {
      await work()
    } catch (problem) {
      setError((problem as Error).message)
    }
    setBusy(false)
  }
  const send = (file: File | undefined) => file && attempt(async () => {
    const result = await request<{ file: string; plan: ImportPlan }>('POST', `${source}/import/plan`, file, undefined, { 'Content-Type': 'text/csv' })
    setUpload({ ...result, name: file.name })
    setMapping(result.plan.mapping)
    setDates(result.plan.dates)
    setMatchBy('')
  })
  const start = () => attempt(async () => {
    const job = await request<Job>('POST', `${source}/import`, {
      file: upload!.file, mapping, matchBy: matchBy || undefined, dates, decimalComma, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    })
    onClose()
    follow(job, () => void refresh(client))
  })

  const title = t('Import {name}', { name: inside(schema.pluralLabel) })
  if (!upload) {
    return (
      <Dialog title={title} onClose={onClose} footer={<Button look="quiet" onClick={onClose}>{t('Cancel')}</Button>}>
        <div
          onDragOver={(event) => { event.preventDefault(); setIsOver(true) }}
          onDragLeave={() => setIsOver(false)}
          onDrop={(event: DragEvent) => { event.preventDefault(); setIsOver(false); void send(event.dataTransfer.files[0]) }}
          className={cx('flex flex-col items-center gap-3 rounded-xl border border-dashed p-8 text-center', isOver ? 'border-accent bg-accent/5' : 'border-control')}
        >
          <input ref={input} type="file" accept=".csv,.tsv,.txt,text/csv" aria-label={t('CSV file')} tabIndex={-1} className="sr-only" onChange={(event) => { void send(event.target.files?.[0]); event.target.value = '' }} />
          <Button look="primary" busy={busy} onClick={() => input.current?.click()}><FileUp aria-hidden className="size-4" />{t('Choose a CSV file')}</Button>
          <p className="text-muted">{t('or drop it here. The first row must hold the names of the columns. Nothing is saved yet.')}</p>
        </div>
        {error && <p role="alert" className="mt-3 text-danger">{error}</p>}
      </Dialog>
    )
  }

  const { plan } = upload
  const missing = matchBy ? [] : plan.fields.filter((field) => field.required && mapping[field.name] === undefined)
  return (
    <Dialog
      wide
      title={title}
      onClose={onClose}
      footer={(
        <>
          <Button look="quiet" className="me-auto" onClick={() => setUpload(undefined)}>{t('Other file')}</Button>
          <Button look="quiet" onClick={onClose}>{t('Cancel')}</Button>
          <Button look="primary" busy={busy} disabled={missing.length > 0 || !Object.keys(mapping).length} onClick={() => void start()}>{t('Import {count} rows', { count: formatNumber(plan.rows) })}</Button>
        </>
      )}
    >
      <p className="mb-4 text-muted">{t('Check which column of {name} goes into which field.', { name: upload.name })}</p>
      <table className="w-full text-start">
        <thead>
          <tr className="border-b border-line text-xs text-muted">
            <th scope="col" className="py-2 pe-3 text-start font-medium">{t('Field')}</th>
            <th scope="col" className="py-2 pe-3 text-start font-medium">{t('Column in the file')}</th>
            <th scope="col" className="py-2 text-start font-medium max-sm:hidden">{t('Example')}</th>
          </tr>
        </thead>
        <tbody>
          {plan.fields.map((field) => {
            const index = mapping[field.name]
            return (
              <tr key={field.name} className="border-b border-line">
                <th scope="row" className="py-1.5 pe-3 text-start font-medium">{field.label}{field.required && <span aria-hidden className="text-danger"> *</span>}</th>
                <td className="py-1.5 pe-3">
                  <Select
                    label={t('Column for {name}', { name: field.label })}
                    className="w-full"
                    value={index === undefined ? '' : String(index)}
                    onChange={(value) => {
                      const { [field.name]: _, ...rest } = mapping
                      setMapping(value === '' ? rest : { ...rest, [field.name]: Number(value) })
                      if (value === '' && matchBy === field.name) setMatchBy('')
                    }}
                  >
                    <option value="">{t('Leave out')}</option>
                    {plan.headers.map((header, at) => <option key={at} value={at}>{header || t('Column {count}', { count: at + 1 })}</option>)}
                  </Select>
                </td>
                <td className="max-w-48 truncate py-1.5 text-muted max-sm:hidden">{index === undefined ? '' : plan.sample.map((row) => row[index]).find(Boolean) ?? ''}</td>
              </tr>
            )
          })}
        </tbody>
      </table>
      <div className="mt-5 flex flex-wrap gap-x-6 gap-y-3">
        {plan.matchBy.length > 0 && (
          <Labelled text={t('Records that already exist')}>
            <Select label={t('Records that already exist')} value={matchBy} onChange={setMatchBy}>
              <option value="">{t('Only add new records')}</option>
              {plan.fields.filter((field) => plan.matchBy.includes(field.name) && mapping[field.name] !== undefined)
                .map((field) => <option key={field.name} value={field.name}>{t('Change them, found by {name}', { name: field.label })}</option>)}
            </Select>
          </Labelled>
        )}
        <Labelled text={t('Dates in the file')}>
          <Select label={t('Dates in the file')} value={dates} onChange={(value) => setDates(value as ImportPlan['dates'])}>
            <option value="yearFirst">2026-12-31</option>
            <option value="dayFirst">31/12/2026</option>
            <option value="monthFirst">12/31/2026</option>
          </Select>
        </Labelled>
        <Labelled text={t('Numbers in the file')}>
          <Select label={t('Numbers in the file')} value={decimalComma ? 'comma' : 'point'} onChange={(value) => setDecimalComma(value === 'comma')}>
            <option value="point">1,234.50</option>
            <option value="comma">1.234,50</option>
          </Select>
        </Labelled>
      </div>
      {missing.length > 0 && <p role="status" className="mt-4 text-danger">{t('Pick a column for: {names}.', { names: missing.map((field) => field.label).join(', ') })}</p>}
      {error && <p role="alert" className="mt-4 text-danger">{error}</p>}
    </Dialog>
  )
}

function Labelled({ text, children }: { text: string; children: React.ReactNode }) {
  return <div className="flex flex-col gap-1.5"><span aria-hidden className="font-medium">{text}</span>{children}</div>
}
