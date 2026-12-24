import { Paperclip, Upload, X } from 'lucide-react'
import { useEffect, useRef, useState, type DragEvent } from 'react'
import { request, type Field, type Value } from '../api'
import { fileAddress, fileName, isAddress } from '../lib/files'
import { cx, t } from '../lib/text'
import { Button } from '../ui/parts'
import type { FormTarget } from './useForm'

/** Sends a file and returns the name that the form saves. */
export async function sendFile(file: File, field: Field, target: FormTarget, nested?: string) {
  if (field.maxBytes && file.size > field.maxBytes) throw new Error(t('The file is larger than {count} MB.', { count: Math.round(field.maxBytes / 1024 / 1024) }))
  const query = new URLSearchParams({ field: field.name, ...(target.id && { key: target.id }), ...(target.action && { action: target.action }), ...(nested && { nested }) })
  const headers = { 'Content-Type': 'application/octet-stream', 'X-File-Name': encodeURIComponent(file.name) }
  return (await request<{ value: string }>('POST', `${target.source}/uploads?${query}`, file, undefined, headers)).value
}

export function UploadInput({ id, field, value, onChange, target, nested, describedBy, invalid }: {
  id: string
  field: Field
  value: Value
  onChange: (value: Value) => void
  target: FormTarget
  nested?: string
  describedBy?: string
  invalid: boolean
}) {
  const input = useRef<HTMLInputElement>(null)
  const [local, setLocal] = useState<{ value: string; name: string; url: string }>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [isOver, setIsOver] = useState(false)
  useEffect(() => () => { if (local) URL.revokeObjectURL(local.url) }, [local])

  const send = async (file: File | undefined) => {
    if (!file) return
    setError(undefined)
    setBusy(true)
    try {
      const stored = await sendFile(file, field, target, nested)
      setLocal({ value: stored, name: file.name, url: URL.createObjectURL(file) })
      onChange(stored)
    } catch (problem) {
      setError((problem as Error).message)
    } finally {
      setBusy(false)
      if (input.current) input.current.value = ''
    }
  }

  const text = typeof value === 'string' ? value : ''
  const isLocal = local?.value === text
  const url = !text ? undefined : isLocal ? local!.url : target.id && nested?.includes(':') && !text.startsWith('upload:') ? fileAddress(target.source, target.id, nested.split(':')[0], text, true) : target.id && !nested && !text.startsWith('upload:') ? fileAddress(target.source, target.id, field.name, text) : isAddress(text) ? text : undefined
  const drop = (event: DragEvent) => {
    event.preventDefault()
    setIsOver(false)
    void send(event.dataTransfer.files[0])
  }

  return (
    <div>
      <div
        onDragOver={(event) => { event.preventDefault(); setIsOver(true) }}
        onDragLeave={() => setIsOver(false)}
        onDrop={drop}
        className={cx('flex flex-wrap items-center gap-3 rounded-lg border border-dashed p-3', isOver ? 'border-accent bg-accent/5' : invalid ? 'border-danger' : 'border-control')}
      >
        {text && (field.kind === 'image' && url
          ? <img src={url} alt="" className="size-14 rounded-md object-cover" />
          : <Paperclip aria-hidden className="size-4 text-muted" />)}
        {text && (url ? <a href={url} target="_blank" rel="noreferrer" className="min-w-0 truncate text-accent hover:underline">{isLocal ? local!.name : fileName(text)}</a> : <span className="min-w-0 truncate">{isLocal ? local!.name : fileName(text)}</span>)}
        <input ref={input} id={id} type="file" aria-describedby={describedBy} accept={field.extensions?.join(',')} disabled={busy} onChange={(event) => void send(event.target.files?.[0])} className="sr-only" tabIndex={-1} />
        <Button busy={busy} onClick={() => input.current?.click()} aria-label={`${text ? t('Replace') : t('Choose a file')}: ${field.label}`}>
          {!busy && <Upload aria-hidden className="size-4" />}
          {text ? t('Replace') : t('Choose a file')}
        </Button>
        {!text && <span className="text-muted">{t('or drop it here')}</span>}
        {text && <Button look="quiet" square aria-label={`${t('Remove')}: ${field.label}`} onClick={() => onChange(null)}><X aria-hidden className="size-4" /></Button>}
      </div>
      {error && <p role="alert" className="mt-1 text-danger">{error}</p>}
    </div>
  )
}
