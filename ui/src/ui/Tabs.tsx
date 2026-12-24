import { useId, type KeyboardEvent, type ReactNode } from 'react'
import { cx } from '../lib/text'
import { Icon } from './parts'

export type Tab = { name: string; label: string; icon?: string; hasError?: boolean }

export function Tabs({ tabs, active, onChange, label, children }: {
  tabs: Tab[]
  active: string
  onChange: (name: string) => void
  label: string
  children: ReactNode
}) {
  const id = useId()
  const move = (event: KeyboardEvent<HTMLDivElement>) => {
    const isRtl = getComputedStyle(event.currentTarget).direction === 'rtl'
    const step = event.key === (isRtl ? 'ArrowLeft' : 'ArrowRight') ? 1 : event.key === (isRtl ? 'ArrowRight' : 'ArrowLeft') ? -1 : 0
    if (!step) return
    const next = (tabs.findIndex((tab) => tab.name === active) + step + tabs.length) % tabs.length
    onChange(tabs[next].name)
    ;(event.currentTarget.children[next] as HTMLElement).focus()
  }
  return (
    <div>
      <div role="tablist" aria-label={label} onKeyDown={move} className="mb-4 flex gap-1 overflow-x-auto overflow-y-hidden border-b border-line">
        {tabs.map((tab, index) => (
          <button
            key={tab.name}
            type="button"
            role="tab"
            id={`${id}-${index}`}
            aria-selected={tab.name === active}
            aria-controls={id}
            tabIndex={tab.name === active ? 0 : -1}
            onClick={() => onChange(tab.name)}
            className={cx('-mb-px inline-flex items-center gap-2 border-b-2 px-3 py-2 font-medium whitespace-nowrap outline-offset-[-2px]', tab.name === active ? 'border-accent text-ink' : 'border-transparent text-muted hover:text-ink')}
          >
            {tab.icon && <Icon name={tab.icon} />}
            {tab.label}
            {tab.hasError && <span aria-hidden className="size-1.5 rounded-full bg-danger" />}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={id} aria-labelledby={`${id}-${tabs.findIndex((tab) => tab.name === active)}`}>{children}</div>
    </div>
  )
}
