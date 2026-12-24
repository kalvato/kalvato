import { useQuery } from '@tanstack/react-query'
import { Menu as MenuIcon, Search, X } from 'lucide-react'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import mark from '../../assets/brand/kalvato-mark.svg'
import { request, type Meta, type Schema } from './api'
import { isMac, pageCommands } from './lib/commands'
import { Link, useRoute } from './lib/router'
import { useLive } from './lib/live'
import { useStored } from './lib/store'
import { cx, t } from './lib/text'
import { setBrand, useTitle } from './lib/title'
import { ListPage } from './list/ListPage'
import { usePage } from './plugins'
import { EditPage, NewPage, SinglePage } from './record/Pages'
import { RecordPage } from './record/RecordPage'
import { Jobs } from './lib/jobs'
import { Banner } from './shell/Banner'
import { Inbox } from './shell/Inbox'
import { Navigation, PageTabs } from './shell/Navigation'
import { TenantSwitcher } from './shell/TenantSwitcher'
import { UserMenu } from './shell/UserMenu'
import { Button, Failure, Guard, Icon, Loading } from './ui/parts'
import { Toasts } from './ui/toast'

const Finder = lazy(() => import('./shell/Finder'))
const AskPage = lazy(() => import('./ask/AskPage'))
const AgentsPage = lazy(() => import('./agents/AgentsPage'))
const DashboardPage = lazy(() => import('./dashboard/DashboardPage'))
const SettingsPage = lazy(() => import('./settings/SettingsPage'))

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
  const [isFinding, setIsFinding] = useState(false)
  const [keys] = useStored('keys', 'on')
  const main = useRef<HTMLElement>(null)
  useLive(meta.isLive)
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
      if (event.key.toLowerCase() === 'k' && (event.metaKey || event.ctrlKey) && !event.shiftKey && !event.altKey) {
        event.preventDefault()
        // A dialog that is open has the word. Its work must not get lost behind another one.
        if (!document.querySelector('dialog[open]')) setIsFinding(true)
        return
      }
      const isPlain = keys === 'on' && !isTyping && !event.metaKey && !event.ctrlKey && !event.altKey && !event.repeat && !event.defaultPrevented
      const command = isPlain && !document.querySelector('dialog[open]') ? pageCommands().find((item) => item.key === event.key) : undefined
      if (command) {
        event.preventDefault()
        command.run()
      } else if (event.key === '/' && isPlain) {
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
  }, [keys])

  return (
    <div className="flex min-h-dvh flex-col lg:flex-row">
      <a href="#content" onClick={(event) => { event.preventDefault(); main.current?.focus() }} className="fixed start-2 top-2 z-50 -translate-y-20 rounded-lg bg-solid px-4 py-2 text-white focus:translate-y-0">
        {t('Skip to content')}
      </a>
      {meta.account?.actBack && <Acting name={meta.user} address={meta.account.actBack} />}
      <div className="flex items-center gap-3 border-b border-line bg-surface px-4 py-2 lg:hidden">
        <Button look="quiet" square aria-label={t('Menu')} aria-expanded={isMenuOpen} onClick={() => setIsMenuOpen(true)}><MenuIcon aria-hidden className="size-5" /></Button>
        <span className="font-heading font-semibold">{meta.name}</span>
        <Button look="quiet" square className="ms-auto" aria-label={t('Search everything')} onClick={() => setIsFinding(true)}><Search aria-hidden className="size-5" /></Button>
      </div>
      {isMenuOpen && <div className="fixed inset-0 z-30 bg-black/50 lg:hidden" onClick={() => setIsMenuOpen(false)} />}
      <div className={cx(
        'z-40 flex w-60 shrink-0 flex-col border-e border-line bg-side max-lg:fixed max-lg:inset-y-0 max-lg:start-0 lg:sticky lg:top-0 lg:h-dvh',
        !isMenuOpen && 'max-lg:hidden',
      )}>
        <div className="flex items-center gap-2.5 px-5 pt-5 pb-4">
          <Link to="" className="flex min-w-0 items-center gap-2.5 rounded">
            <Logo meta={meta} />
          </Link>
          <Button look="quiet" square aria-label={t('Close menu')} className="ms-auto lg:hidden" onClick={() => setIsMenuOpen(false)}><X aria-hidden className="size-5" /></Button>
        </div>
        <TenantSwitcher meta={meta} />
        <div className="px-3 pb-2 max-lg:hidden">
          <button type="button" aria-keyshortcuts={isMac ? 'Meta+K' : 'Control+K'} onClick={() => setIsFinding(true)} className="flex min-h-8.5 w-full items-center gap-2.5 rounded-lg border border-line bg-surface px-2 text-muted hover:text-ink">
            <Search aria-hidden className="size-4 shrink-0" /><span className="truncate">{t('Search everything')}</span>
            <kbd aria-hidden className="ms-auto shrink-0 text-xs">{isMac ? '⌘K' : 'Ctrl K'}</kbd>
          </button>
        </div>
        <Navigation meta={meta} path={path} />
        <div className="flex items-center gap-1 border-t border-line p-2">
          <UserMenu meta={meta} />
          {meta.keepsData && <Inbox canAnnounce={meta.canAnnounce} />}
        </div>
      </div>
      <main ref={main} id="content" tabIndex={-1} className="min-w-0 flex-1 p-4 outline-none sm:px-8 sm:py-6">
        {meta.hasBanner && <Banner />}
        <div className="max-w-[100rem]">
          <PageTabs meta={meta} path={path} />
          <Guard key={path}><Suspense fallback={<Loading />}><Page key={parts.slice(0, parts[0] === '-' ? 3 : 1).join('/')} meta={meta} parts={parts} /></Suspense></Guard>
        </div>
      </main>
      {isFinding && <Suspense><Finder meta={meta} onClose={() => setIsFinding(false)} /></Suspense>}
      <Toasts><Jobs /></Toasts>
    </div>
  )
}

/** Stays in view, so that nobody forgets whose account this is. */
function Acting({ name, address }: { name?: string; address: string }) {
  const [isBusy, setIsBusy] = useState(false)
  const stop = async () => {
    setIsBusy(true)
    await fetch(address, { method: 'POST', headers: { 'X-Kalvato': '1' } })
    location.assign(document.baseURI)
  }
  return (
    <aside aria-label={t('Acting as another user')} className="fixed start-1/2 bottom-3 z-40 flex w-max max-w-[calc(100vw-1.5rem)] -translate-x-1/2 items-center gap-3 rounded-lg border border-accent bg-surface py-1.5 ps-4 pe-1.5 shadow-lg rtl:translate-x-1/2">
      <span className="min-w-0">{t('You are acting as {name}.', { name: `\u2068${name}\u2069` })}</span>
      <Button disabled={isBusy} onClick={() => void stop()}>{t('Stop')}</Button>
    </aside>
  )
}

function Logo({ meta }: { meta: Meta }) {
  if (!meta.logo) {
    return (
      <>
        <img src={mark} alt="" className="h-6 w-auto" />
        <span className="truncate font-heading text-base font-semibold">{meta.name}</span>
      </>
    )
  }
  return (
    <>
      <img src={meta.logo} alt={meta.name} className={cx('h-7 w-auto max-w-full object-contain', meta.darkLogo && 'dark:hidden')} />
      {meta.darkLogo && <img src={meta.darkLogo} alt={meta.name} className="hidden h-7 w-auto max-w-full object-contain dark:block" />}
    </>
  )
}

function Page({ meta, parts }: { meta: Meta; parts: string[] }) {
  if (!parts.length) return meta.home ? <DashboardPage name={meta.home} /> : <Home meta={meta} />
  if (parts[0] === '-') {
    return parts[1] === 'dashboards' ? <DashboardPage name={parts[2]} /> : parts[1] === 'pages' ? <PluginPage name={parts[2]} /> : parts[1] === 'settings' && parts[2] ? <SettingsPage name={parts[2]} /> : parts[1] === 'agents' && meta.hasAgents ? <AgentsPage /> : parts[1] === 'ask' && meta.hasQuestions ? <AskPage meta={meta} /> : <Failure error={new Error(t('This page does not exist.'))} />
  }
  return <ResourcePage name={parts[0]} record={parts[1]} page={parts[2]} />
}

function PluginPage({ name }: { name: string }) {
  const { data, error, refetch } = useQuery({
    queryKey: ['page', name],
    queryFn: ({ signal }) => request<{ title: string; component: string; data?: unknown }>('GET', `pages/${encodeURIComponent(name)}`, undefined, signal),
  })
  const Custom = usePage(data?.component ?? '')
  useTitle(data?.title)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  return (
    <>
      <h1 className="mb-6 font-heading text-2xl font-semibold">{data.title}</h1>
      {Custom ? <Custom title={data.title} data={data.data} /> : <p className="text-muted">{t('The component “{name}” is not loaded.', { name: data.component })}</p>}
    </>
  )
}

function Home({ meta }: { meta: Meta }) {
  useTitle(undefined)
  return (
    <>
      <h1 className="mb-6 font-heading text-2xl font-semibold">{meta.name}</h1>
      {meta.menu.length === 0 && <p className="text-muted">{t('There is nothing you can open yet.')}</p>}
      <ul className="max-w-2xl border-t border-line">
        {meta.menu.filter((item) => !item.isExternal).map((item) => (
          <li key={item.name} className="border-b border-line">
            <Link to={item.name} className="flex items-center gap-3 px-2 py-3 font-medium hover:bg-hover">
              <Icon name={item.icon ?? 'table-2'} className="text-muted" />
              {item.label}
            </Link>
          </li>
        ))}
      </ul>
    </>
  )
}

function ResourcePage({ name, record, page }: { name: string; record?: string; page?: string }) {
  const { data, error, refetch } = useQuery({
    queryKey: ['schema', name],
    queryFn: ({ signal }) => request<Schema>('GET', `resources/${encodeURIComponent(name)}`, undefined, signal),
  })
  useTitle(record ? undefined : data?.pluralLabel)
  if (error) return <Failure error={error} retry={refetch} />
  if (!data) return <Loading />
  if (record === 'new') return <NewPage key="new" schema={data} />
  if (record && page === 'edit') return <EditPage key={record} schema={data} id={record} />
  if (record) return <RecordPage key={record} schema={data} id={record} />
  return data.single ? <SinglePage schema={data} /> : <ListPage schema={data} />
}
