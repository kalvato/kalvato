import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, request, type BlockItem, type Field, type FormSchema, type Item, type Value, type Values } from '../api'
import { t } from '../lib/text'

export type FormTarget = {
  /** The address of the list on the server. */
  source: string
  /** The record to change. Leave out to add one. */
  id?: string
  copyOf?: string
  /** The action whose form is filled in. */
  action?: string
}

export type Errors = Record<string, string[]>
export const same = (a: unknown, b: unknown) => JSON.stringify(a ?? null) === JSON.stringify(b ?? null)
const isEmpty = (value: Value) => value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)

/** Leaves out what only the browser uses, such as the mark that keeps new rows apart. */
function clean(field: Field, value: Value): Value {
  if (field.kind === 'blocks') return ((value ?? []) as BlockItem[]).map(({ type, values }) => ({ type, values })) as unknown as Value
  if (field.kind !== 'repeater') return value ?? null
  const locked = new Set(field.items!.fields.filter((item) => item.readOnly).map((item) => item.name))
  return ((value ?? []) as unknown as Item[]).map(({ key, values }) => ({
    key: key ?? null,
    values: Object.fromEntries(Object.entries(values).filter(([name]) => !locked.has(name))),
  })) as unknown as Value
}

/** The checks that need no server. The server repeats all of them. */
export function checkField(field: Field, value: Value): string | undefined {
  if (field.readOnly) return
  if (field.kind === 'repeater') {
    const count = ((value ?? []) as Value[]).length
    const least = Math.max(field.minItems ?? 0, field.required ? 1 : 0)
    return count < least ? t('Add at least {count}.', { count: least }) : undefined
  }
  if (isEmpty(value)) return field.required ? t('This field is required.') : undefined
  if (Array.isArray(value) && field.maxItems !== undefined && value.length > field.maxItems) return t('There can be at most {count}.', { count: field.maxItems })
  if (Array.isArray(value) && field.minItems && value.length < field.minItems) return t('Add at least {count}.', { count: field.minItems })
  if (typeof value === 'string' && field.minLength && value.length < field.minLength) return t('Use at least {count} characters.', { count: field.minLength })
  if (typeof value === 'string' && field.mask && value.length !== field.mask.length) return t('Use the format {value}.', { value: field.mask })
  if (typeof value === 'string' && field.maxLength && value.length > field.maxLength && !value.startsWith('upload:')) return t('Use at most {count} characters.', { count: field.maxLength })
  if (field.kind === 'number' || field.kind === 'money') {
    if (field.min !== undefined && Number(value) < field.min) return t('Enter {count} or more.', { count: field.min })
    if (field.max !== undefined && Number(value) > field.max) return t('Enter {count} or less.', { count: field.max })
  }
}

export function checkAll(fields: Field[], values: Values, prefix = ''): Errors {
  const errors: Errors = {}
  for (const field of fields) {
    const message = checkField(field, values[field.name])
    if (message) errors[prefix + field.name] = [message]
    if (field.kind === 'blocks') {
      ;((values[field.name] ?? []) as BlockItem[]).forEach((item, index) =>
        Object.assign(errors, checkAll(field.blocks!.find((block) => block.name === item.type)?.form.fields ?? [], item.values, `${prefix}${field.name}.${index}.`)))
    }
    if (field.kind === 'repeater') {
      ;((values[field.name] ?? []) as unknown as Item[]).forEach((item, index) =>
        Object.assign(errors, checkAll(field.items!.fields, item.values, `${prefix}${field.name}.${index}.`)))
    }
  }
  return errors
}

/** Loads a form, keeps what is filled in, and saves it. */
export function useForm({ source, id, copyOf, action }: FormTarget) {
  const client = useQueryClient()
  const target = { key: id, copyOf, action }
  const loaded = useQuery({
    queryKey: ['form', source, target],
    queryFn: ({ signal }) => request<FormSchema>('POST', `${source}/form`, target, signal),
    // A form that is open must not change by itself.
    staleTime: Infinity,
    gcTime: 0,
    refetchOnMount: 'always',
  })
  const [schema, setSchema] = useState<FormSchema>()
  const [initial, setInitial] = useState<Values>({})
  const [values, setValues] = useState<Values>({})
  const [errors, setErrors] = useState<Errors>({})
  const [conflicts, setConflicts] = useState<Values>()
  const [message, setMessage] = useState<string>()
  const [busy, setBusy] = useState(false)
  const latest = useRef(values)
  latest.current = values
  const started = useRef(false)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  const asked = useRef(0)

  useEffect(() => {
    if (!loaded.data || loaded.isFetching || started.current) return
    started.current = true
    setSchema(loaded.data)
    setInitial(loaded.data.values)
    setValues(loaded.data.values)
  }, [loaded.data, loaded.isFetching])
  useEffect(() => () => clearTimeout(timer.current), [])

  const changedNames = (current: Values) => Object.keys(current).filter((name) => !same(current[name], initial[name]))
  const isDirty = changedNames(values).length > 0

  // An action always gets everything that was filled in.
  const isWhole = id === undefined || action !== undefined

  /** What to send: everything for a new record, and only the changes for an existing one. */
  const collect = (form: FormSchema, current: Values) => {
    const names = isWhole ? Object.keys(current) : changedNames(current)
    return Object.fromEntries(form.fields.filter((field) => !field.readOnly && names.includes(field.name)).map((field) => [field.name, clean(field, current[field.name])]))
  }

  /** Some fields depend on others. The rules are written in C#, so the server works them out. */
  const refresh = async (changed: string) => {
    const number = ++asked.current
    const sent = latest.current
    try {
      const next = await request<FormSchema>('POST', `${source}/form`, { ...target, values: collect(schema!, sent), changed })
      if (number !== asked.current) return
      setSchema(next)
      setValues((current) => {
        const merged = { ...current }
        for (const [name, value] of Object.entries(next.values)) {
          // Keeps what was typed in the meantime, and text that is not finished yet.
          const isNew = !(name in current)
          const isUntouched = same(current[name], sent[name])
          if (isNew || (name !== changed && isUntouched)) merged[name] = merge(next, name, current[name], value)
        }
        return merged
      })
    } catch (error) {
      if (number === asked.current) setMessage((error as Error).message)
    }
  }

  const change = useCallback((name: string, value: Value) => {
    setValues((current) => ({ ...current, [name]: value }))
    latest.current = { ...latest.current, [name]: value }
    setErrors((current) => Object.fromEntries(Object.entries(current).filter(([key]) => key !== name && !key.startsWith(name + '.'))))
    if (schema?.live.includes(name)) {
      clearTimeout(timer.current)
      timer.current = setTimeout(() => void refresh(name), 250)
    }
    // refresh reads the newest values from a ref
  }, [schema, initial])

  const save = async (send: (body: { values: Values; original?: Values }) => Promise<void>) => {
    if (!schema || busy) return false
    const found = checkAll(schema.fields, values)
    setErrors(found)
    setMessage(undefined)
    if (Object.keys(found).length) return false
    const sent = collect(schema, values)
    setBusy(true)
    try {
      await send({ values: sent, original: isWhole ? undefined : Object.fromEntries(Object.keys(sent).map((name) => [name, initial[name] ?? null])) })
      setConflicts(undefined)
      client.removeQueries({ queryKey: ['form'], type: 'inactive' })
      return true
    } catch (error) {
      if (!(error instanceof ApiError)) throw error
      if (error.errors) setErrors(error.errors)
      const theirs = (error.details as { fields?: Values } | undefined)?.fields
      if (theirs) setConflicts(theirs)
      setMessage(error.message)
      return false
    } finally {
      setBusy(false)
    }
  }

  /** Both people changed the same field. One of the two values wins. */
  const settle = (name: string, useTheirs: boolean) => {
    const theirs = conflicts![name]
    setInitial((current) => ({ ...current, [name]: theirs }))
    if (useTheirs) change(name, theirs)
    const { [name]: _, ...rest } = conflicts!
    setConflicts(Object.keys(rest).length ? rest : undefined)
    if (!Object.keys(rest).length) setMessage(undefined)
  }

  return { schema, values, errors, setErrors, change, save, busy, isDirty, message, conflicts, settle, target, error: loaded.error, reload: loaded.refetch }
}

/** The server does not know about the marks of new rows, so rows with the same content keep theirs. */
function merge(schema: FormSchema, name: string, old: Value, value: Value): Value {
  if (schema.fields.find((field) => field.name === name)?.kind !== 'repeater') return value
  const field = schema.fields.find((item) => item.name === name)!
  return same(clean(field, old), clean(field, value)) ? old : value
}
