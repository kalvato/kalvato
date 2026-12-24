import { useEffect, useRef, useSyncExternalStore } from 'react'

/** Something that the page on the screen can do. The search shows it, and a key can start it. */
export type Command = { label: string; icon?: string; danger?: boolean; key?: string; run: () => void }

let sets: (() => Command[])[] = []
const listeners = new Set<() => void>()
const change = (next: typeof sets) => {
  sets = next
  listeners.forEach((listener) => listener())
}

/** Offers what a page can do for as long as it is open. */
export function useCommands(commands: Command[], on = true) {
  const latest = useRef(commands)
  useEffect(() => { latest.current = commands })
  useEffect(() => {
    if (!on) return
    const read = () => latest.current
    change([...sets, read])
    return () => change(sets.filter((set) => set !== read))
  }, [on])
}

export const pageCommands = () => sets.flatMap((read) => read())

export const usePageCommands = () => {
  useSyncExternalStore((listener) => { listeners.add(listener); return () => void listeners.delete(listener) }, () => sets)
  return pageCommands()
}

/** An action that was picked on another page. It starts when its list is open. */
let waiting: { resource: string; name: string } | undefined
const asked = 'kalvato:start'

export function startLater(resource: string, name: string) {
  waiting = { resource, name }
  dispatchEvent(new Event(asked))
}

export function useStart(resource: string, start: (name: string) => void, on: boolean) {
  const latest = useRef(start)
  useEffect(() => { latest.current = start })
  useEffect(() => {
    if (!on) return
    const look = () => {
      if (waiting?.resource !== resource) return
      const { name } = waiting
      waiting = undefined
      latest.current(name)
    }
    look()
    addEventListener(asked, look)
    return () => removeEventListener(asked, look)
  }, [resource, on])
}

export const isMac = /Mac|iPhone|iPad/.test(navigator.userAgent)
