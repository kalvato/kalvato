import { useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { address } from '../api'

/** Many changes in a row are shown together, so that a busy shop does not keep every browser loading. */
const pause = 2500

/** What a change of records never touches. A form keeps what was typed, and saving it finds changes by others. */
const fixed = ['form', 'schema', 'meta', 'page', 'views', 'tenants', 'commands', 'search']

/** Loads the data on the page again when somebody else changed something. */
export function useLive(isOn: boolean) {
  const client = useQueryClient()
  useEffect(() => {
    if (!isOn) return
    let source: EventSource | undefined
    let wait: number | undefined
    let retry: number | undefined
    let shown = -pause
    let missed = false

    const show = () => {
      wait = undefined
      shown = performance.now()
      void client.invalidateQueries({ predicate: (query) => !fixed.includes(String(query.queryKey[0])) })
    }
    const change = () => { wait ??= window.setTimeout(show, Math.max(0, shown + pause - performance.now())) }

    const close = () => {
      clearTimeout(retry)
      if (source) missed = true
      source?.close()
      source = undefined
    }
    const open = () => {
      // A hidden tab is not connected. Browsers allow few connections to one server, and nobody is looking.
      if (document.hidden || source) return
      const now = source = new EventSource(address('api/changes'))
      now.onopen = () => {
        if (missed) change()
        missed = false
      }
      now.onmessage = change
      now.onerror = () => {
        missed = true
        if (now.readyState !== EventSource.CLOSED) return
        // The server refused, so the browser gives up. The session may have ended, which the next click shows.
        close()
        retry = window.setTimeout(open, 30_000)
      }
    }
    const turn = () => (document.hidden ? close() : open())

    open()
    document.addEventListener('visibilitychange', turn)
    return () => {
      document.removeEventListener('visibilitychange', turn)
      clearTimeout(wait)
      close()
    }
  }, [client, isOn])
}
