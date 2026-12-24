import { CircleCheck, CircleX, Info, TriangleAlert, X } from 'lucide-react'
import { useSyncExternalStore, type ReactNode } from 'react'
import type { Tone } from '../api'
import { t } from '../lib/text'

type Toast = { id: number; text: string; tone: Tone }

let toasts: Toast[] = []
let next = 1
const listeners = new Set<() => void>()
const update = (list: Toast[]) => {
  toasts = list
  listeners.forEach((listener) => listener())
}
const remove = (id: number) => update(toasts.filter((toast) => toast.id !== id))

/** Shows a short message. Errors stay until they are closed. */
export function toast(text: string, tone: Tone = 'success') {
  const id = next++
  update([...toasts.slice(-3), { id, text, tone }])
  if (tone !== 'danger') setTimeout(() => remove(id), 6000)
}

const icons = { success: CircleCheck, danger: CircleX, warning: TriangleAlert, info: Info, neutral: Info, primary: Info }

export function Toasts({ children }: { children?: ReactNode }) {
  const list = useSyncExternalStore((listener) => {
    listeners.add(listener)
    return () => listeners.delete(listener)
  }, () => toasts)
  return (
    <div className="pointer-events-none fixed inset-x-4 bottom-4 z-50 flex flex-col items-end gap-2">
      {children}
      <div role="status" className="flex flex-col items-end gap-2">
      {list.map(({ id, text, tone }) => {
        const Current = icons[tone]
        return (
          <div key={id} className={`tone-${tone} pointer-events-auto flex max-w-sm items-start gap-3 rounded-xl border border-line bg-raised py-3 ps-4 pe-2 shadow-xl`}>
            <Current aria-hidden className="mt-0.5 size-4 shrink-0 text-(--tone)" />
            <p className="wrap-anywhere">{text}</p>
            <button type="button" aria-label={t('Close message')} onClick={() => remove(id)} className="flex size-6 shrink-0 items-center justify-center rounded text-muted hover:text-ink">
              <X aria-hidden className="size-4" />
            </button>
          </div>
        )
      })}
      </div>
    </div>
  )
}
