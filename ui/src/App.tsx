import { useQuery } from '@tanstack/react-query'
import { Laptop, Menu as MenuIcon, Moon, Sun, X } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import mark from '../../assets/brand/kalvato-mark.svg'
import { request, type Meta, type Schema } from './api'
import { Link, useRoute } from './lib/router'
import { useStored } from './lib/store'
import { cx, t } from './lib/text'
import { setBrand, useTitle } from './lib/title'
import { ListPage } from './list/ListPage'
import { RecordPage } from './record/RecordPage'
import { Button, Failure, Icon, Loading } from './ui/parts'

export function App() {
  const { data, error, refetch } = useQuery({ queryKey: ['meta'], queryFn: ({ signal }) => request<Meta>('GET', 'meta', undefined, signal) })
  if (error) return <main><Failure error={error} retry={refetch} /></main>
  if (!data) return <main><Loading /></main>
  setBrand(data.name)
  return <Shell meta={data} />
}

function Shell({ meta }: { meta: Meta }) {
  const { path, parts } = useRoute()
  const [isMenuOpen, setIsMenuOpen] = useState(false)
  const main = useRef<HTMLElement>(null)
  const last = useRef(path)

  // Screen readers continue at the new page, not at the link that opened it.
  useEffect(() => {
    if (last.current === path) return
    last.current = path
    setIsMenuOpen(false)
    main.current?.focus({ preventScroll: true })
  }, [path])

  useEffect(() => {
    const listen = (event: KeyboardEvent) => {
      const isTyping = (event.target as Element).closest('input, textarea, select, dialog, [contenteditable]')
      if (event.key === '/' && !isTyping && !event.metaKey && !event.ctrlKey) {
        const box = document.querySelector<HTMLElement>('[data-search]')
        if (!box) return
        event.preventDefault()
        box.focus()
      } else if (event.key === 'Escape') {
        setIsMenuOpen(false)
      }
    }
    addEventListener('keydown', listen)
    return () => removeEventListener('keydown', listen)
  }, [])

  return (
    <div className="flex min-h-dvh flex-col lg:flex-row">
      <a href="#content" onClick={(event) => { event.preventDefault(); main.current?.focus() }} className="fixed start-2 top-2 z-50 -translate-y-20 rounded-lg bg-solid px-4 py-2 text-white focus:translate-y-0">
        {t('Skip to content')}
      </a>
      <div className="flex items-center gap-3 border-b border-line bg-surface px-4 py-2 lg:hidden">
        <Button look="quiet" square aria-label={t('Menu')} aria-expanded={isMenuOpen} onClick={() => setIsMenuOpen(true)}><MenuIcon aria-hidden className="size-5" /></Button>
        <span className="font-heading font-bold">{meta.name}</span>
      </div>
      {isMenuOpen && <div className="fixed inset-0 z-30 bg-black/50 lg:hidden" onClick={() => setIsMenuOpen(false)} />}
      <div className={cx(
        'z-40 flex w-64 shrink-0 flex-col border-e border-line bg-surface max-lg:fixed max-lg:inset-y-0 max-lg:start-0 lg:sticky lg:top-0 lg:h-dvh',
        !isMenuOpen && 'max-lg:hidden',
      )}>
        <div className="flex items-center gap-2.5 px-5 pt-5 pb-4">
          <Link to="" className="flex min-w-0 items-center gap-2.5 rounded">
            <img src={mark} alt="" className="h-6 w-auto" />
            <span className="truncate font-heading text-base font-bold">{meta.name}</span>
          </Link>
          <Button look="quiet" square aria-label={t('Close menu')} className="ms-auto lg:hidden" onClick={() => setIsMenuOpen(false)}><X aria-hidden className="size-5" /></Button>
        </div>
        <Navigation meta={meta} active={parts[0]} />
        <div className="flex items-center gap-2 border-t border-line p-3">
          <span className="min-w-0 flex-1 truncate px-2 text-muted">{meta.user}</span>
          <ThemeButton />
        </div>
      </div>
      <main ref={main} id="content" tabIndex={-1} className="min-w-0 flex-1 p-4 outline-none sm:p-8">
        <div className="mx-auto max-w-7xl">
          <Page key={parts[0]} meta={meta} parts={parts} />
        </div>
      </main>
    </div>
  )
}

function Navigation({ meta, active }: { meta: Meta; active?: string }) {
  const groups = [...new Set(meta.resources.map((item) => item.group ?? ''))]
  return (
    <nav aria-label={t('Main')} className="flex-1 overflow-y-auto px-3 pb-4">
      {groups.map((group) => (
        <div key={group} className="mb-4">
          {group && <h2 className="px-2 pb-1 text-xs font-medium text-muted">{group}</h2>}
          <ul>
            {meta.resources.filter((item) => (item.group ?? '') === group).map((item) => (
              <li key={item.name}>
                <Link
                  to={item.name}
                  aria-current={item.name === active ? 'page' : undefined}
                  className={cx('flex min-h-9 items-center gap-2.5 rounded-lg px-2 outline-offset-[-2px]', item.name === active ? 'bg-accent/10 font-medium text-accent' : 'hover:bg-hover')}
                >
                  <Icon name={item.icon ?? 'table-2'} className={item.name === active ? '' : 'text-muted'} />
                  <span className="truncate">{item.label}</span>
                </Link>
              </li>
            ))}
          </ul>
        </div>
      ))}
    </nav>
  )
}

const themes = [
  { name: 'system', label: 'Theme: same as this device', Icon: Laptop },
  { name: 'light', label: 'Theme: light', Icon: Sun },
  { name: 'dark', label: 'Theme: dark', Icon: Moon },
]

function ThemeButton() {
  const [theme, setTheme] = useStored('theme', 'system')
  const index = Math.max(0, themes.findIndex((item) => item.name === theme))
  const { label, Icon: Current } = themes[index]
  useEffect(() => {
    document.documentElement.dataset.theme = theme
  }, [theme])
  return (
    <Button look="quiet" square aria-label={t(label)} title={t(label)} onClick={() => setTheme(themes[(index + 1) % themes.length].name)}>
      <Current aria-hidden className="size-4" />
    </Button>
  )
}

function Page({ meta, parts: [resource, record] }: { meta: Meta; parts: string[] }) {
  if (!resource) return <Home meta={meta} />
  return <ResourcePage name={resource} record={record} />
}

function Home({ meta }: { meta: Meta }) {
  useTitle(undefined)
  return (
    <>
      <h1 className="mb-6 font-heading text-2xl font-bold">{meta.name}</h1>
      {meta.resources.length === 0 && <p className="text-muted">{t('There is nothing you can open yet.')}</p>}
      <ul className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
        {meta.resources.map((item) => (
          <li key={item.name}>
            <Link to={item.name} className="flex items-center gap-3 rounded-xl border border-line bg-surface p-4 font-medium hover:border-accent">
              <Icon name={item.icon ?? 'table-2'} className="size-5 text-accent" />
              {item.label}
            </Link>
          </li>
        ))}
      </ul>
    </>
  )
}

function ResourcePage({ name, record }: { name: string; record?: string }) {
  const { data, error, refetch } = useQuery({
    queryKey: ['schema', name],
    queryFn: ({ signal }) => request<Schema>('GET', `resources/${encodeURIComponent(name)}`, undefined, signal),
  })
  useTitle(record ? undefined : data?.pluralLabel)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  return record ? <RecordPage key={record} schema={data} id={record} /> : <ListPage schema={data} />
}
