import { useQuery } from '@tanstack/react-query'
import { ChevronRight, ExternalLink } from 'lucide-react'
import { request, type MenuBadge, type MenuItem, type Meta } from '../api'
import { formatNumber } from '../lib/format'
import { Link } from '../lib/router'
import { useStored } from '../lib/store'
import { cx, t } from '../lib/text'
import { Slot } from '../plugins'
import { Icon } from '../ui/parts'

/** True for the entry whose page, or a page below it, is open. */
export const isOpen = (item: MenuItem, path: string) => !item.isExternal && (item.name === '' ? path === '' : path === item.name || path.startsWith(item.name + '/'))

/** The page for questions. It comes with a package, so it is not part of the menu of the panel. */
export const questionsItem = (): MenuItem => ({ name: '-/ask', label: t('Questions'), icon: 'message-circle-question-mark' })

type Entry = MenuItem & { pages?: MenuItem[] }

/** Pages of one set share an entry. It stands where the first of them would be. */
function entriesOf(meta: Meta): Entry[] {
  const seen = new Set<string>()
  return meta.menu.flatMap((item): Entry[] => {
    if (!item.pageGroup) return [item]
    if (seen.has(item.pageGroup)) return []
    seen.add(item.pageGroup)
    const look = meta.pageGroups.find((group) => group.name === item.pageGroup)
    return [{ ...item, label: item.pageGroup, icon: look?.icon ?? item.icon, pages: meta.menu.filter((other) => other.pageGroup === item.pageGroup) }]
  })
}

export function Navigation({ meta, path }: { meta: Meta; path: string }) {
  const { data: badges = [] } = useQuery({
    queryKey: ['badges'],
    queryFn: ({ signal }) => request<MenuBadge[]>('GET', 'badges', undefined, signal),
    enabled: meta.hasBadges,
    refetchInterval: 60_000,
  })
  const [closed, setClosed] = useStored<Record<string, boolean>>('menu', {})
  const entries = [...entriesOf(meta), ...(meta.hasQuestions ? [questionsItem()] : [])]
  const groups = [...new Set(entries.map((item) => item.group ?? ''))]
  return (
    <nav aria-label={t('Main')} className="flex-1 overflow-y-auto px-3 pb-4">
      <Slot name="menu.top" />
      {groups.map((group) => {
        const look = meta.groups.find((item) => item.name === group)
        const items = entries.filter((item) => (item.group ?? '') === group)
        const isClosed = !!group && (closed[group] ?? look?.collapsed ?? false)
        return (
          <div key={group} className="mt-4 first:mt-1">
            {group && (
              <h2>
                <button type="button" aria-expanded={!isClosed} onClick={() => setClosed({ ...closed, [group]: !isClosed })} className="group flex w-full items-center gap-2 rounded-lg px-2 py-1 text-xs text-muted outline-offset-[-2px] hover:text-ink">
                  {look?.icon && <Icon name={look.icon} className="size-3.5" />}
                  {group}
                  <ChevronRight aria-hidden className={cx('ms-auto size-3.5 opacity-0 transition group-hover:opacity-100 group-focus-visible:opacity-100', isClosed ? 'opacity-100 rtl:rotate-180' : 'rotate-90')} />
                </button>
              </h2>
            )}
            {!isClosed && <ul>{items.map((item) => <li key={item.name + item.label}><Item item={item} path={path} badges={badges} /></li>)}</ul>}
          </div>
        )
      })}
      <Slot name="menu.bottom" />
    </nav>
  )
}

function Item({ item, path, badges }: { item: Entry; path: string; badges: MenuBadge[] }) {
  const isActive = (item.pages ?? [item]).some((page) => isOpen(page, path))
  const own = badges.filter((badge) => (item.pages ?? [item]).some((page) => page.name === badge.name))
  const className = cx('flex min-h-8 items-center gap-2.5 rounded-lg px-2 outline-offset-[-2px]', isActive ? 'bg-ink/7 font-medium' : 'hover:bg-ink/4')
  const content = (
    <>
      <Icon name={item.icon ?? 'table-2'} className={isActive ? 'text-accent' : 'text-muted'} />
      <span className="truncate">{item.label}</span>
      {own.map((badge) => (
        <span key={badge.name} className={`tone-${badge.tone} ms-auto rounded-full bg-(--tone)/18 px-1.5 text-xs font-medium text-ink tabular-nums`}>{badge.text.replace(/\d+/, (digits) => formatNumber(Number(digits)))}</span>
      ))}
      {item.newTab && <><ExternalLink aria-hidden className="ms-auto size-3.5 text-muted" /><span className="sr-only">{t('Opens in a new tab')}</span></>}
    </>
  )
  return item.isExternal || item.newTab
    ? <a href={item.isExternal ? item.name : new URL(item.name, document.baseURI).href} target={item.newTab ? '_blank' : undefined} rel="noreferrer" className={className}>{content}</a>
    : <Link to={item.name} aria-current={isActive ? 'page' : undefined} className={className}>{content}</Link>
}

/** The other pages of the same set, above the page. */
export function PageTabs({ meta, path }: { meta: Meta; path: string }) {
  const set = meta.menu.find((item) => item.pageGroup && isOpen(item, path))?.pageGroup
  if (!set) return null
  return (
    <nav aria-label={set} className="mb-5 flex gap-1 overflow-x-auto border-b border-line">
      {meta.menu.filter((item) => item.pageGroup === set).map((item) => (
        <Link
          key={item.name}
          to={item.name}
          aria-current={isOpen(item, path) ? 'page' : undefined}
          className={cx('-mb-px border-b-2 px-3 py-2 whitespace-nowrap outline-offset-[-2px]', isOpen(item, path) ? 'border-accent font-medium' : 'border-transparent text-muted hover:text-ink')}
        >
          {item.label}
        </Link>
      ))}
    </nav>
  )
}
