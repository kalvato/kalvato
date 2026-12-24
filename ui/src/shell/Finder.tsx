import { useQuery } from '@tanstack/react-query'
import { LoaderCircle, Search } from 'lucide-react'
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'
import { request, type Meta, type SearchResult, type StartCommand } from '../api'
import { startLater, usePageCommands, type Command } from '../lib/commands'
import { navigate, recordPath } from '../lib/router'
import { cx, inside, t } from '../lib/text'
import { Icon, useDelayed } from '../ui/parts'
import { questionsItem } from './Navigation'

type Item = Omit<Command, 'key'> & { id: string; detail?: string; hint?: string }
type Group = { label: string; items: Item[] }

/** Every word must be somewhere in the text. */
const fits = (label: string, words: string[]) => words.every((word) => label.toLowerCase().includes(word))

/** Finds records, pages and actions from anywhere. */
export default function Finder({ meta, onClose }: { meta: Meta; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const id = useId()
  const [text, setText] = useState('')
  const [at, setAt] = useState(0)
  const wanted = useDelayed(text.trim(), 120)
  const { data: found, isFetching, error } = useQuery({
    queryKey: ['search', wanted],
    queryFn: ({ signal }) => request<SearchResult>('POST', 'search', { search: wanted }, signal),
    enabled: wanted.length > 0,
    placeholderData: (last) => (wanted ? last : undefined),
  })
  const { data: starts = [] } = useQuery({ queryKey: ['commands'], queryFn: ({ signal }) => request<StartCommand[]>('GET', 'commands', undefined, signal) })
  const here = usePageCommands()

  useEffect(() => {
    const element = dialog.current!
    if (!element.open) element.showModal()
    return () => element.close()
  }, [])

  const words = text.toLowerCase().split(/\s+/).filter(Boolean)
  const actions: Item[] = starts.map((item) => ({
    id: `start:${item.resource}:${item.name ?? ''}`,
    label: item.name ? item.label : t('New {name}', { name: inside(item.label) }),
    detail: item.name ? item.resourceLabel : undefined,
    icon: item.icon,
    run: () => {
      navigate(item.name ? item.resource : `${item.resource}/new`)
      if (item.name) startLater(item.resource, item.name)
    },
  }))
  const agents = meta.hasAgents ? [{ name: '-/agents', label: t('Agents'), icon: 'bot', group: undefined, isExternal: false, newTab: false }] : []
  const questions = meta.hasQuestions ? [questionsItem()] : []
  const pages: Item[] = [...meta.menu, ...questions, ...meta.userMenu, ...agents].map((item) => ({
    id: `page:${item.name}`,
    label: item.label,
    detail: item.group,
    icon: item.icon ?? 'arrow-up-right',
    run: () => {
      if (item.newTab) window.open(item.name, '_blank', 'noreferrer')
      else if (item.isExternal) location.assign(item.name)
      else navigate(item.name)
    },
  }))
  const groups: Group[] = [
    { label: t('On this page'), items: here.map((item, index) => ({ ...item, id: `here:${index}`, hint: item.key })).filter((item) => fits(item.label, words)) },
    ...(words.length ? found?.groups ?? [] : []).map((group) => ({
      label: group.label,
      items: group.hits.map((hit) => ({ id: `${group.resource}:${hit.key}`, label: hit.title, detail: hit.detail, icon: group.icon, run: () => navigate(recordPath(group.resource, hit.key)) })),
    })),
    { label: t('Pages'), items: pages.filter((item) => fits(item.label, words)) },
    { label: t('Actions'), items: actions.filter((item) => fits(`${item.label} ${item.detail ?? ''}`, words)) },
  ].filter((group) => group.items.length > 0)
  const items = groups.flatMap((group) => group.items)
  const current = Math.min(at, items.length - 1)
  const isBusy = isFetching || wanted !== text.trim()

  useEffect(() => setAt(0), [text])
  useEffect(() => {
    // Newer browsers return a promise here, which React would take for a function that cleans up.
    void document.getElementById(`${id}-${current}`)?.scrollIntoView({ block: 'nearest' })
  }, [id, current])

  const pick = (item: Item) => {
    onClose()
    // The dialog gives the focus back first. What starts now can take it from there.
    setTimeout(item.run)
  }
  const press = (event: KeyboardEvent) => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
    if (step && items.length) {
      event.preventDefault()
      setAt((current + step + items.length) % items.length)
    } else if (event.key === 'Enter' && !event.nativeEvent.isComposing && items[current]) {
      event.preventDefault()
      pick(items[current])
    }
  }

  let index = -1
  return (
    <dialog
      ref={dialog}
      aria-label={t('Search everything')}
      onCancel={(event) => { event.preventDefault(); onClose() }}
      onClick={(event) => { if (event.target === dialog.current) onClose() }}
      className="mx-auto mt-[12vh] mb-0 max-h-[70vh] w-[calc(100%-2rem)] max-w-xl flex-col overflow-hidden rounded-2xl border border-line bg-raised text-ink shadow-2xl open:flex"
    >
      <div className="flex items-center gap-3 border-b border-line px-4">
        {isBusy ? <LoaderCircle aria-hidden className="size-4 shrink-0 animate-spin text-muted" /> : <Search aria-hidden className="size-4 shrink-0 text-muted" />}
        <input
          autoFocus
          role="combobox"
          aria-expanded={items.length > 0}
          aria-controls={id}
          aria-autocomplete="list"
          aria-activedescendant={items.length ? `${id}-${current}` : undefined}
          aria-label={t('Search everything')}
          placeholder={t('Find a record, a page or an action')}
          value={text}
          maxLength={200}
          onChange={(event) => setText(event.target.value)}
          onKeyDown={press}
          className="min-h-13 w-full bg-transparent text-base outline-none placeholder:text-muted"
        />
      </div>
      <div id={id} role="listbox" tabIndex={-1} aria-label={t('Results')} className={cx('overflow-y-auto p-2', items.length === 0 && 'hidden')}>
        {groups.map((group, place) => (
          <div key={group.label + place} role="group" aria-labelledby={`${id}-group-${place}`} className="pb-1.5">
            <div id={`${id}-group-${place}`} role="presentation" className="px-2.5 pt-2 pb-1 text-xs text-muted">{group.label}</div>
            {group.items.map((item) => {
              index += 1
              const mine = index
              return (
                <div
                  key={item.id}
                  id={`${id}-${mine}`}
                  role="option"
                  aria-selected={mine === current}
                  onMouseMove={() => setAt(mine)}
                  onClick={() => pick(item)}
                  className={cx('flex min-h-9 cursor-pointer items-center gap-2.5 rounded-md px-2.5', mine === current && 'bg-ink/8', item.danger && 'text-danger')}
                >
                  <Icon name={item.icon ?? 'zap'} className={cx('shrink-0', !item.danger && 'text-muted')} />
                  <span className="truncate"><bdi>{item.label}</bdi></span>
                  {item.detail && <span className="truncate text-muted"><bdi>{item.detail}</bdi></span>}
                  {item.hint && <kbd className="ms-auto shrink-0 rounded border border-line px-1.5 text-xs text-muted uppercase">{item.hint}</kbd>}
                </div>
              )
            })}
          </div>
        ))}
      </div>
      <p role="status" className={cx('text-muted', items.length > 0 && !error && found?.isComplete !== false ? 'sr-only' : 'px-4 py-3')}>
        {error ? error.message
          : isBusy ? t('Searching')
          : items.length === 0 ? t('Nothing was found.')
          : found?.isComplete === false && words.length ? t('Some tables took too long and were left out.')
          : t('{count} results', { count: items.length })}
      </p>
    </dialog>
  )
}
