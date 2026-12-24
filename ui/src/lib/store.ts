import { useSyncExternalStore } from 'react'

const changed = 'kalvato:stored'
// Two panels on one site must not share settings.
const name = (key: string) => `kalvato:${new URL(document.baseURI).pathname}:${key}`

/** A setting of this person on this browser. */
export function useStored<T>(key: string, initial: T): [T, (value: T) => void] {
  const text = useSyncExternalStore(
    (listener) => {
      addEventListener(changed, listener)
      addEventListener('storage', listener)
      return () => {
        removeEventListener(changed, listener)
        removeEventListener('storage', listener)
      }
    },
    () => localStorage.getItem(name(key)),
  )
  let value = initial
  if (text !== null) {
    try {
      value = JSON.parse(text)
    } catch {
      // Someone changed the stored text by hand. The initial value still works.
    }
  }
  return [
    value,
    (next) => {
      localStorage.setItem(name(key), JSON.stringify(next))
      dispatchEvent(new Event(changed))
    },
  ]
}
