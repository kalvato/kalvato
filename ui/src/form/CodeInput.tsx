import { css } from '@codemirror/lang-css'
import { html } from '@codemirror/lang-html'
import { javascript } from '@codemirror/lang-javascript'
import { json } from '@codemirror/lang-json'
import { sql } from '@codemirror/lang-sql'
import { xml } from '@codemirror/lang-xml'
import { HighlightStyle, syntaxHighlighting } from '@codemirror/language'
import { EditorState } from '@codemirror/state'
import { tags } from '@lezer/highlight'
import { EditorView, minimalSetup } from 'codemirror'
import { useEffect, useRef } from 'react'
import { cx } from '../lib/text'

const languages: Record<string, () => ReturnType<typeof json>> = { json, html, css, javascript, sql, xml }

const colors = HighlightStyle.define([
  { tag: [tags.keyword, tags.tagName, tags.bool, tags.null], color: 'var(--kv-accent)' },
  { tag: [tags.string, tags.attributeValue], color: 'var(--kv-ok)' },
  { tag: [tags.number, tags.attributeName], color: 'var(--kv-warn)' },
  { tag: [tags.propertyName], color: 'var(--kv-info)' },
  { tag: tags.comment, color: 'var(--kv-muted)' },
])

const look = EditorView.theme({
  '&': { fontSize: '13px' },
  '&.cm-focused': { outline: 'none' },
  '.cm-content': { padding: '8px 4px', minHeight: '8rem', caretColor: 'var(--kv-text)' },
  '.cm-cursor': { borderLeftColor: 'var(--kv-text)' },
  '.cm-selectionBackground, &.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground': { background: 'color-mix(in srgb, var(--kv-accent) 25%, transparent)' },
})

export default function CodeInput({ id, value, onChange, language, labelledBy, describedBy, invalid, disabled }: {
  id: string
  value: string
  onChange: (value: string) => void
  language: string
  labelledBy: string
  describedBy?: string
  invalid: boolean
  disabled: boolean
}) {
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<EditorView>(null)
  const report = useRef(onChange)
  report.current = onChange

  useEffect(() => {
    const editor = new EditorView({
      parent: host.current!,
      doc: pretty(value, language),
      extensions: [
        minimalSetup,
        languages[language]?.() ?? [],
        syntaxHighlighting(colors),
        look,
        EditorView.lineWrapping,
        EditorState.readOnly.of(disabled),
        EditorView.contentAttributes.of({ id, 'aria-labelledby': labelledBy, ...(describedBy && { 'aria-describedby': describedBy }) }),
        EditorView.updateListener.of((update) => update.docChanged && update.view.hasFocus && report.current(update.state.doc.toString())),
      ],
    })
    view.current = editor
    return () => editor.destroy()
    // A new editor is only needed when the kind of text changes.
  }, [language, disabled])

  useEffect(() => {
    const editor = view.current!
    if (editor.hasFocus || editor.state.doc.toString() === value || pretty(value, language) === editor.state.doc.toString()) return
    editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: pretty(value, language) } })
  }, [value, language])

  return <div ref={host} dir="ltr" className={cx('overflow-hidden rounded-lg border bg-surface focus-within:outline-2 focus-within:outline-accent', invalid ? 'border-danger' : 'border-control', disabled && 'bg-hover')} />
}

function pretty(value: string, language: string) {
  if (language !== 'json' || !value || value.includes('\n')) return value
  try {
    return JSON.stringify(JSON.parse(value), null, 2)
  } catch {
    return value
  }
}
