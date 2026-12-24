import { useQuery, useQueryClient } from '@tanstack/react-query'
import { TriangleAlert } from 'lucide-react'
import { useEffect, useId, useRef, useState, type ReactNode, type RefObject } from 'react'
import { refresh } from '../actions/useActions'
import { request, type Field, type Schema, type Values } from '../api'
import { addBlocker } from '../lib/router'
import { inside, t } from '../lib/text'
import { Layout } from '../ui/Layout'
import { useNames } from '../ui/Picker'
import { Button, Dialog, Failure, Loading } from '../ui/parts'
import { describe, FieldInput } from './FieldInput'
import { checkAll, useForm, type FormTarget } from './useForm'

type Send = (body: { values: Values; original?: Values }) => Promise<void>

/** A form with its buttons. */
export function RecordForm({ target, send, submit, onCancel, extra, look = 'primary', dirty }: {
  target: FormTarget
  send: Send
  submit: string
  onCancel?: () => void
  /** Another way to save, such as saving and starting the next record. */
  extra?: { label: string; send: Send }
  look?: 'primary' | 'danger'
  /** Tells a dialog around the form whether something would be lost. */
  dirty?: RefObject<boolean>
}) {
  const form = useForm(target)
  const [creating, setCreating] = useState<{ resource: string; done: (key: string) => void }>()
  const box = useRef<HTMLFormElement>(null)
  const { schema, values, errors, isDirty } = form
  const saved = useRef(false)

  // Leaving the page would lose what was typed.
  useEffect(() => {
    if (dirty) dirty.current = isDirty
    if (!isDirty) return
    const ask = () => saved.current || confirm(t('You have changes that are not saved. Leave this page?'))
    const warn = (event: BeforeUnloadEvent) => { if (!saved.current) event.preventDefault() }
    const remove = addBlocker(ask)
    addEventListener('beforeunload', warn)
    return () => {
      remove()
      removeEventListener('beforeunload', warn)
    }
  }, [isDirty, dirty])

  const firstError = Object.keys(errors)[0]
  useEffect(() => {
    if (!firstError) return
    // The right tab opens first.
    const timer = setTimeout(() => {
      const field = box.current?.querySelector(`[data-field="${CSS.escape(firstError)}"]`)
      field?.querySelector<HTMLElement>('input:not([tabindex="-1"]), select, textarea, button, [contenteditable=true]')?.focus()
    }, 50)
    return () => clearTimeout(timer)
  }, [firstError])

  const run = async (how: Send) => {
    await form.save(async (body) => {
      saved.current = true
      try {
        await how(body)
      } catch (error) {
        saved.current = false
        throw error
      }
    })
  }

  if (form.error) return <Failure error={form.error} retry={form.reload} />
  if (!schema) return <Loading />

  const fields = new Map(schema.fields.map((field) => [field.name, field]))
  const names = Object.keys(errors).map((name) => name.split('.')).map((parts) => (fields.has(parts.join('.')) ? parts.join('.') : parts[0]))
  const other = Object.entries(errors).filter(([name], index) => !fields.has(names[index]) || name === '').flatMap(([, messages]) => messages)
  const footer = (
    <div className="flex flex-wrap items-center gap-2">
      <Button type="submit" look={look} busy={form.busy}>{submit}</Button>
      {extra && <Button disabled={form.busy} onClick={() => void run(extra.send)}>{extra.label}</Button>}
      {onCancel && <Button look="quiet" onClick={onCancel}>{t('Cancel')}</Button>}
    </div>
  )

  return (
    <>
      <form
        ref={box}
        noValidate
        onSubmit={(event) => {
          event.preventDefault()
          // A form inside a dialog must not also submit the form behind it.
          event.stopPropagation()
          void run(send)
        }}
        onKeyDown={(event) => {
          if ((event.ctrlKey || event.metaKey) && event.key === 's') {
            event.preventDefault()
            event.stopPropagation()
            void run(send)
          }
        }}
        className="flex flex-col gap-4"
      >
        {form.message && (
          <div role="alert" className="flex gap-3 rounded-xl border border-danger/30 bg-danger/8 px-4 py-3 text-danger">
            <TriangleAlert aria-hidden className="mt-0.5 size-4 shrink-0" />
            <div><p>{form.message}</p>{other.map((text) => <p key={text}>{text}</p>)}</div>
          </div>
        )}
        {form.conflicts && (
          <ul className="flex flex-col gap-3">
            {Object.entries(form.conflicts).map(([name, theirs]) => (
              <Conflict key={name} field={fields.get(name)} mine={values[name]} theirs={theirs} target={target} settle={(useTheirs) => form.settle(name, useTheirs)} />
            ))}
          </ul>
        )}
        <Layout
          node={schema.layout}
          errors={names}
          footer={footer}
          span={(name) => fields.get(name)?.span ?? 1}
          check={(wanted) => {
            const found = checkAll(schema.fields.filter((field) => wanted.includes(field.name)), values)
            form.setErrors(found)
            return Object.keys(found).length === 0
          }}
          render={(name) => {
            const field = fields.get(name)
            return field && (
              <FieldInput
                field={field}
                value={values[name]}
                onChange={(value) => form.change(name, value)}
                error={errors[name]?.[0]}
                errors={errors}
                context={{ target, values, isLive: schema.live.length > 0, create: (resource, done) => setCreating({ resource, done }) }}
              />
            )
          }}
        />
      </form>
      {creating && <CreateDialog resource={creating.resource} onClose={() => setCreating(undefined)} onDone={(key) => { creating.done(key); setCreating(undefined) }} />}
    </>
  )
}

function Conflict({ field, mine, theirs, target, settle }: { field?: Field; mine: Values[string]; theirs: Values[string]; target: FormTarget; settle: (useTheirs: boolean) => void }) {
  const id = useId()
  const keys = field?.linked ? [mine, theirs].flat().filter(Boolean).map(String) : []
  const nameOf = useNames(`${target.source}/form/options`, keys, { key: target.id, field: field?.name })
  if (!field) return null
  return (
    <li aria-labelledby={id} className="rounded-xl border border-line bg-surface p-4">
      <p id={id} className="mb-2 font-medium">{field.label}</p>
      <div className="grid gap-3 sm:grid-cols-2">
        {[{ label: t('Your value'), value: mine, theirs: false, action: t('Keep mine') }, { label: t('Saved by someone else'), value: theirs, theirs: true, action: t('Use this one') }].map((side) => (
          <div key={side.label} className="flex flex-col items-start gap-2">
            <span className="text-xs text-muted">{side.label}</span>
            <span className="line-clamp-4 wrap-anywhere">{describe(field, side.value, nameOf)}</span>
            <Button onClick={() => settle(side.theirs)}>{side.action}</Button>
          </div>
        ))}
      </div>
    </li>
  )
}

/** Adds a record of another resource without leaving the page. */
function CreateDialog({ resource, onClose, onDone }: { resource: string; onClose: () => void; onDone: (key: string) => void }) {
  const source = `resources/${resource}`
  const { data } = useQuery({ queryKey: ['schema', resource], queryFn: ({ signal }) => request<Schema>('GET', source, undefined, signal) })
  return (
    <FormDialog
      title={data ? t('New {name}', { name: inside(data.label) }) : ''}
      target={{ source }}
      submit={t('Create')}
      onClose={onClose}
      send={async (body) => onDone((await request<{ key: string }>('POST', `${source}/records`, body)).key)}
    />
  )
}

export function FormDialog({ title, target, submit, send, onClose, side, look, intro }: {
  title: ReactNode
  intro?: string
  target: FormTarget
  submit: string
  send: Send
  onClose: () => void
  side?: boolean
  look?: 'primary' | 'danger'
}) {
  const client = useQueryClient()
  const dirty = useRef(false)
  const close = () => (!dirty.current || confirm(t('You have changes that are not saved. Close the form?'))) && onClose()
  return (
    <Dialog title={title} side={side} wide onClose={close}>
      {intro && <p className="mb-4">{intro}</p>}
      <RecordForm
        target={target}
        submit={submit}
        look={look}
        onCancel={close}
        dirty={dirty}
        send={async (body) => {
          await send(body)
          void refresh(client)
        }}
      />
    </Dialog>
  )
}
