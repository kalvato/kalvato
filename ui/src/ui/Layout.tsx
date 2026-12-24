import { Check } from 'lucide-react'
import { createContext, use, useEffect, useState, type CSSProperties, type ReactNode } from 'react'
import type { LayoutNode } from '../api'
import { cx, t } from '../lib/text'
import { Button, Icon } from './parts'
import { Tabs } from './Tabs'

export type LayoutOptions = {
  render: (name: string) => ReactNode
  /** Zero is the whole width. */
  span: (name: string) => number
  /** Fields with a message, so that the right tab opens. */
  errors?: string[]
  /** Checks the fields of a step before the next one opens. */
  check?: (names: string[]) => boolean
  /** Shown on the last step only. */
  footer?: ReactNode
}

const Options = createContext<LayoutOptions>(null!)

export const fieldsOf = (node: LayoutNode): string[] => (node.field ? [node.field] : node.children.flatMap(fieldsOf))
const find = (node: LayoutNode, kind: LayoutNode['kind']): boolean => node.kind === kind || node.children.some((child) => find(child, kind))

/** Places fields or values in sections, tabs, steps and columns. */
export function Layout({ node, ...options }: LayoutOptions & { node: LayoutNode }) {
  return (
    <Options value={options}>
      <div className="@container flex flex-col gap-8">
        <Parts node={node} card />
        {!find(node, 'steps') && options.footer && <div className="border-t border-line pt-5">{options.footer}</div>}
      </div>
    </Options>
  )
}

/** Fields that follow each other share one box. */
function Parts({ node, card = false }: { node: LayoutNode; card?: boolean }) {
  const groups: LayoutNode[][] = []
  for (const child of node.children) {
    const last = groups[groups.length - 1]
    if (child.kind === 'field' && last?.[0].kind === 'field') last.push(child)
    else groups.push([child])
  }
  return groups.map((group, index) => (group[0].kind === 'field'
    ? <Box key={index} card={card}><Fields nodes={group} columns={node.columns} /></Box>
    : <Part key={index} node={group[0]} card={card} />))
}

const Box = ({ card, children }: { card: boolean; children: ReactNode }) => (card ? <div>{children}</div> : children)

function Fields({ nodes, columns }: { nodes: LayoutNode[]; columns: number }) {
  const { render, span } = use(Options)
  return (
    <div className="@container">
      <div className="layout-grid" style={{ '--columns': columns } as CSSProperties}>
        {nodes.map((node) => {
          const wide = span(node.field!)
          return <div key={node.field} className={cx('min-w-0', wide === 0 && 'col-span-full')} style={wide > 1 ? { '--span': Math.min(wide, columns) } as CSSProperties : undefined}>{render(node.field!)}</div>
        })}
      </div>
    </div>
  )
}

function Part({ node, card }: { node: LayoutNode; card: boolean }) {
  switch (node.kind) {
    case 'section': {
      const heading = (
        <>
          {node.icon && <Icon name={node.icon} className="me-2 align-[-0.15em] text-muted" />}
          <span className="font-heading font-semibold">{node.title}</span>
        </>
      )
      if (!node.collapsed) {
        return (
          <section className={cx('grid gap-x-8 gap-y-4 border-t border-line pt-5', card && 'first:border-t-0 first:pt-0 @3xl:grid-cols-[12rem_minmax(0,1fr)]')}>
            <header>
              <h2>{heading}</h2>
              {node.text && <p className="mt-1 text-muted">{node.text}</p>}
            </header>
            <div className="flex min-w-0 flex-col gap-5"><Parts node={node} /></div>
          </section>
        )
      }
      return (
        <details className="group border-t border-line pt-4">
          <summary className="flex list-none items-center gap-3 rounded-lg">
            <span className="min-w-0">
              <span className="block">{heading}</span>
              {node.text && <span className="block text-muted">{node.text}</span>}
            </span>
            <Icon name="chevron-down" className="ms-auto text-muted transition-transform group-open:rotate-180" />
          </summary>
          <div className="flex flex-col gap-5 pt-4"><Parts node={node} /></div>
        </details>
      )
    }
    case 'tabs':
      return <TabParts node={node} card={card} />
    case 'steps':
      return <StepParts node={node} card={card} />
    case 'callout':
      return (
        <div className={`tone-${node.tone} flex gap-3 rounded-xl border border-(--tone)/30 bg-(--tone)/8 px-4 py-3`}>
          <Icon name={node.icon ?? 'info'} className="mt-0.5 text-(--tone)" />
          <div>
            {node.title && <p className="font-medium">{node.title}</p>}
            <p>{node.text}</p>
          </div>
        </div>
      )
    case 'fieldset':
      return (
        <fieldset className="min-w-0 rounded-xl border border-line px-4 pt-2 pb-4">
          <legend className="px-1.5 font-medium">{node.title}</legend>
          <div className="flex flex-col gap-5"><Parts node={node} /></div>
        </fieldset>
      )
    case 'split':
      return (
        <div className="@container">
          <div className="grid gap-x-8 gap-y-5 @3xl:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
            {node.children.map((part, index) => <div key={index} className={cx('flex min-w-0 flex-col gap-5', index > 0 && '@3xl:border-s @3xl:border-line @3xl:ps-8')}><Parts node={part} /></div>)}
          </div>
        </div>
      )
    case 'text':
      return <p className="max-w-prose whitespace-pre-line text-muted">{node.text}</p>
    case 'divider':
      return <hr className="border-line" />
    default:
      return <Box card={card}><div className="flex flex-col gap-5"><Parts node={node} /></div></Box>
  }
}

function useErrorPart(node: LayoutNode, open: (index: number) => void) {
  const { errors } = use(Options)
  const text = errors?.join()
  useEffect(() => {
    if (!text) return
    const index = node.children.findIndex((part) => fieldsOf(part).some((name) => text.split(',').includes(name)))
    if (index >= 0) open(index)
    // Only new messages move the person to another part.
  }, [text])
  return (part: LayoutNode) => fieldsOf(part).some((name) => errors?.includes(name))
}

function TabParts({ node, card }: { node: LayoutNode; card: boolean }) {
  const [active, setActive] = useState(0)
  const hasError = useErrorPart(node, setActive)
  const current = Math.min(active, node.children.length - 1)
  return (
    <Tabs
      label={t('Parts')}
      tabs={node.children.map((part, index) => ({ name: String(index), label: part.title!, icon: part.icon, hasError: hasError(part) }))}
      active={String(current)}
      onChange={(name) => setActive(Number(name))}
    >
      <div className="flex flex-col gap-8 pt-2"><Parts node={node.children[current]} card={card} /></div>
    </Tabs>
  )
}

function StepParts({ node, card }: { node: LayoutNode; card: boolean }) {
  const { check, footer } = use(Options)
  const [active, setActive] = useState(0)
  useErrorPart(node, setActive)
  const current = Math.min(active, node.children.length - 1)
  const isLast = current === node.children.length - 1
  return (
    <div className="flex flex-col gap-6">
      <ol className="flex flex-wrap gap-x-6 gap-y-2">
        {node.children.map((step, index) => (
          <li key={index} aria-current={index === current ? 'step' : undefined} className={cx('flex items-center gap-2', index === current ? 'font-medium' : 'text-muted')}>
            <span className={cx('flex size-6 items-center justify-center rounded-full text-xs', index <= current ? 'bg-solid text-white' : 'border border-control')}>
              {index < current ? <Check aria-hidden className="size-3.5" /> : index + 1}
            </span>
            {step.title}
          </li>
        ))}
      </ol>
      <Parts node={node.children[current]} card={card} />
      <div className="flex flex-wrap items-center gap-2">
        {current > 0 && <Button onClick={() => setActive(current - 1)}>{t('Back')}</Button>}
        {isLast ? footer : <Button look="primary" onClick={() => (check?.(fieldsOf(node.children[current])) ?? true) && setActive(current + 1)}>{t('Next')}</Button>}
      </div>
    </div>
  )
}
