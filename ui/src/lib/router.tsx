import { useMemo, useSyncExternalStore, type AnchorHTMLAttributes, type MouseEvent } from 'react'
import { address } from '../api'

const changed = 'kalvato:navigate'

function subscribe(listener: () => void) {
  const back = () => {
    if (!mayLeave()) return history.pushState(null, '', shown)
    shown = location.href
    listener()
  }
  addEventListener('popstate', back)
  addEventListener(changed, listener)
  return () => {
    removeEventListener('popstate', back)
    removeEventListener(changed, listener)
  }
}

const blockers = new Set<() => boolean>()
const mayLeave = () => [...blockers].every((ask) => ask())

/** Asks before leaving a page with unsaved changes. The function returns false to stay. */
export function addBlocker(ask: () => boolean) {
  blockers.add(ask)
  return () => void blockers.delete(ask)
}

/** The address of the last page that was shown, to return to when someone stays on a page. */
let shown = location.href

export function navigate(to: string, { replace = false } = {}) {
  if (!replace && !mayLeave()) return
  history[replace ? 'replaceState' : 'pushState'](null, '', address(to || '.'))
  shown = location.href
  dispatchEvent(new Event(changed))
  if (!replace) scrollTo(0, 0)
}

/** The path below the panel, in parts, and the query. */
export function useRoute() {
  const href = useSyncExternalStore(subscribe, () => location.href)
  return useMemo(() => {
    const url = new URL(href)
    const base = new URL(document.baseURI).pathname
    const path = url.pathname.startsWith(base) ? url.pathname.slice(base.length) : ''
    return { path, parts: path.split('/').filter(Boolean).map(decodeURIComponent), query: url.searchParams }
  }, [href])
}

/** True for a plain click that the browser should not handle in another way, such as opening a new tab. */
export const isPlainClick = (event: MouseEvent) =>
  event.button === 0 && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey && !event.defaultPrevented

export function Link({ to, onClick, ...rest }: { to: string } & AnchorHTMLAttributes<HTMLAnchorElement>) {
  return (
    <a
      {...rest}
      href={address(to || '.')}
      onClick={(event) => {
        onClick?.(event)
        if (!isPlainClick(event)) return
        event.preventDefault()
        navigate(to)
      }}
    />
  )
}

export const editPath = (resource: string, key: string) => `${recordPath(resource, key)}/edit`
export const recordPath = (resource: string, key: string) => `${resource}/${encodeURIComponent(key)}`
