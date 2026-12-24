import { ChevronDown, LoaderCircle } from 'lucide-react'
import {
  Component, useEffect, useId, useLayoutEffect, useRef, useState,
  type ButtonHTMLAttributes, type CSSProperties, type ReactNode,
} from 'react'
import { address, type Choice, type Tone } from '../api'
import { cx, t } from '../lib/text'

/** An icon chosen by the app, loaded by name from the server. */
export function Icon({ name, className }: { name: string; className?: string }) {
  return <span aria-hidden className={cx('icon', className)} style={{ '--icon': `url("${address(`icons/${encodeURIComponent(name)}.svg`)}")` } as CSSProperties} />
}

const looks = {
  primary: 'bg-solid text-white hover:bg-solid-hover',
  danger: 'bg-[#b81f37] text-white hover:bg-[#96182c]',
  plain: 'border border-line bg-surface hover:bg-hover',
  quiet: 'text-muted hover:bg-hover hover:text-ink',
}

export type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & { look?: keyof typeof looks; busy?: boolean; square?: boolean }

export function buttonClass(look: keyof typeof looks = 'plain', square = false) {
  return cx(
    'inline-flex min-h-8.5 items-center justify-center gap-2 rounded-lg font-medium whitespace-nowrap transition-colors disabled:opacity-60',
    square ? 'size-8.5' : 'px-3 py-1',
    looks[look],
  )
}

export function Button({ look = 'plain', busy, square, className, children, disabled, ...rest }: ButtonProps) {
  return (
    <button type="button" {...rest} disabled={disabled || busy} aria-busy={busy || undefined} className={cx(buttonClass(look, square), className)}>
      {busy && <LoaderCircle aria-hidden className="size-4 animate-spin" />}
      {children}
    </button>
  )
}

export function Badge({ choice, tone, children }: { choice?: Choice; tone?: Tone; children?: ReactNode }) {
  return (
    <span className={cx('badge', `tone-${choice?.tone ?? tone ?? 'neutral'}`)}>
      {choice?.icon && <Icon name={choice.icon} className="size-4" />}
      {!choice?.icon && (choice ?? tone) && <span aria-hidden className="dot" />}
      {choice?.label ?? children}
    </span>
  )
}

/** A button that opens a small panel. Escape or a click outside closes it. */
export function Popover({ button, label, children, look = 'plain', square, align = 'start', className, disabled, id: buttonId, describedBy, invalid }: {
  button: ReactNode
  /** The name for screen readers, when the button shows only an icon. */
  label?: string
  children: (close: () => void) => ReactNode
  look?: ButtonProps['look']
  square?: boolean
  align?: 'start' | 'end'
  className?: string
  disabled?: boolean
  id?: string
  describedBy?: string
  invalid?: boolean
}) {
  const id = useId()
  const trigger = useRef<HTMLButtonElement>(null)
  const panel = useRef<HTMLDivElement>(null)
  const [open, setOpen] = useState(false)

  useLayoutEffect(() => {
    if (!open) return
    const place = () => {
      const [from, size] = [trigger.current!.getBoundingClientRect(), panel.current!.getBoundingClientRect()]
      const isRtl = getComputedStyle(trigger.current!).direction === 'rtl'
      const atLeft = (align === 'start') !== isRtl
      const left = atLeft ? from.left : from.right - size.width
      const below = innerHeight - from.bottom - 12
      const above = from.top - 12
      const goesUp = size.height > below && above > below
      Object.assign(panel.current!.style, {
        left: `${Math.max(8, Math.min(left, innerWidth - size.width - 8))}px`,
        top: goesUp ? 'auto' : `${from.bottom + 4}px`,
        bottom: goesUp ? `${innerHeight - from.top + 4}px` : 'auto',
        maxHeight: `${Math.max(160, goesUp ? above : below)}px`,
      })
    }
    place()
    const observer = new ResizeObserver(place)
    observer.observe(panel.current!)
    addEventListener('scroll', place, true)
    addEventListener('resize', place)
    return () => {
      observer.disconnect()
      removeEventListener('scroll', place, true)
      removeEventListener('resize', place)
    }
  }, [open, align])

  return (
    <>
      <button ref={trigger} id={buttonId} type="button" popoverTarget={id} aria-describedby={describedBy} data-invalid={invalid || undefined} aria-label={label} title={label} aria-expanded={open} disabled={disabled} className={cx(buttonClass(look, square), className)}>
        {button}
      </button>
      <div
        ref={panel}
        id={id}
        popover="auto"
        onToggle={(event) => setOpen((event as unknown as ToggleEvent).newState === 'open')}
        className="fixed inset-auto m-0 overflow-auto rounded-xl border border-line bg-raised shadow-xl"
      >
        {open && children(() => panel.current?.hidePopover())}
      </div>
    </>
  )
}

/** A dialog in the middle or at the side of the page. The browser keeps the focus inside and returns it afterwards. */
export function Dialog({ title, onClose, children, footer, side = false, wide = false }: {
  title: ReactNode
  onClose: () => void
  children: ReactNode
  footer?: ReactNode
  side?: boolean
  wide?: boolean
}) {
  const ref = useRef<HTMLDialogElement>(null)
  const id = useId()
  useEffect(() => {
    const dialog = ref.current!
    if (!dialog.open) dialog.showModal()
    return () => dialog.close()
  }, [])
  return (
    <dialog
      ref={ref}
      aria-labelledby={id}
      onCancel={(event) => {
        if (event.target !== ref.current) return
        event.preventDefault()
        onClose()
      }}
      className={cx(
        'flex-col bg-raised text-ink shadow-2xl open:flex',
        side ? 'ms-auto me-0 my-0 h-dvh max-h-none w-full max-w-2xl border-s border-line' : cx('m-auto w-[calc(100%-2rem)] rounded-2xl border border-line', wide ? 'max-w-3xl' : 'max-w-lg'),
      )}
    >
      <h2 id={id} className="px-6 pt-5 pb-3 font-heading text-lg font-semibold">{title}</h2>
      <div className="flex-1 overflow-auto px-6 pt-1 pb-5">{children}</div>
      {footer && <div className="flex flex-wrap justify-end gap-2 border-t border-line px-6 py-4">{footer}</div>}
    </dialog>
  )
}

export function Select({ value, onChange, children, label, className }: {
  value: string
  onChange: (value: string) => void
  children: ReactNode
  label: string
  className?: string
}) {
  return (
    <span className={cx('relative inline-block', className)}>
      <select aria-label={label} value={value} onChange={(event) => onChange(event.target.value)} className="field appearance-none border-line pe-8">
        {children}
      </select>
      <ChevronDown aria-hidden className="pointer-events-none absolute end-2.5 top-1/2 size-4 -translate-y-1/2 text-muted" />
    </span>
  )
}

export function Loading() {
  return (
    <div role="status" className="flex justify-center p-12 text-muted">
      <LoaderCircle aria-hidden className="size-5 animate-spin" />
      <span className="sr-only">{t('Loading')}</span>
    </div>
  )
}

export function Failure({ error, retry }: { error: Error; retry?: () => void }) {
  return (
    <div role="alert" className="flex flex-col items-center gap-4 p-12 text-center">
      <p className="text-danger">{error.message}</p>
      {retry && <Button onClick={retry}>{t('Try again')}</Button>}
    </div>
  )
}

/** Keeps the menu usable when a page breaks. */
export class Guard extends Component<{ children: ReactNode }, { error?: Error }> {
  state: { error?: Error } = {}

  static getDerivedStateFromError = (error: Error) => ({ error })

  render() {
    return this.state.error
      ? <Failure error={new Error(t('This page could not be shown.'))} retry={() => this.setState({ error: undefined })} />
      : this.props.children
  }
}

/** Waits until typing stops. */
export function useDelayed<T>(value: T, wait = 250) {
  const [delayed, setDelayed] = useState(value)
  useEffect(() => {
    const timer = setTimeout(() => setDelayed(value), wait)
    return () => clearTimeout(timer)
  }, [value, wait])
  return delayed
}
