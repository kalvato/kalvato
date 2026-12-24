import { EllipsisVertical } from 'lucide-react'
import type { KeyboardEvent, ReactNode } from 'react'
import { cx } from '../lib/text'
import { Icon, Popover } from '../ui/parts'

export type MenuEntry = { label: string; icon?: string; danger?: boolean; run: () => void }

/** A button with a list of things to do. */
export function ActionMenu({ label, entries, button }: { label: string; entries: MenuEntry[]; button?: ReactNode }) {
  if (entries.length === 0) return null
  const move = (event: KeyboardEvent<HTMLDivElement>) => {
    const items = [...event.currentTarget.children] as HTMLElement[]
    const at = items.indexOf(document.activeElement as HTMLElement)
    const next = event.key === 'ArrowDown' ? at + 1 : event.key === 'ArrowUp' ? at - 1 : event.key === 'Home' ? 0 : event.key === 'End' ? -1 : undefined
    if (next === undefined) return
    event.preventDefault()
    // Keeps the arrow keys away from the rows of the list.
    event.stopPropagation()
    items.at(next % items.length)?.focus()
  }
  return (
    <Popover square={!button} look={button ? 'plain' : 'quiet'} align="end" label={label} button={button ?? <EllipsisVertical aria-hidden className="size-4" />}>
      {(close) => (
        <div role="menu" aria-label={label} onKeyDown={move} className="flex min-w-44 flex-col p-1.5">
          {entries.map((entry, index) => (
            <button
              key={entry.label}
              type="button"
              role="menuitem"
              autoFocus={index === 0}
              onClick={() => { close(); entry.run() }}
              className={cx('flex min-h-9 items-center gap-2.5 rounded-md px-2.5 text-start outline-offset-[-2px] hover:bg-hover', entry.danger && 'text-danger')}
            >
              <Icon name={entry.icon ?? 'zap'} className={entry.danger ? '' : 'text-muted'} />
              {entry.label}
            </button>
          ))}
        </div>
      )}
    </Popover>
  )
}
