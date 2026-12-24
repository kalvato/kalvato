import { EditorContent, useEditor, useEditorState } from '@tiptap/react'
import StarterKit from '@tiptap/starter-kit'
import { Bold, Code, Heading2, Heading3, Italic, Link, List, ListOrdered, Quote, Redo2, Strikethrough, Undo2 } from 'lucide-react'
import { useEffect, useRef } from 'react'
import { cx, t } from '../lib/text'

export default function RichText({ id, value, onChange, labelledBy, describedBy, invalid, disabled }: {
  id: string
  value: string
  onChange: (value: string | null) => void
  labelledBy: string
  describedBy?: string
  invalid: boolean
  disabled: boolean
}) {
  // What the editor holds now. Only a different value from outside is written back into it.
  const current = useRef(value)
  const editor = useEditor({
    // The page's content security policy and design cover the styles.
    injectCSS: false,
    extensions: [StarterKit.configure({ heading: { levels: [2, 3] }, link: { openOnClick: false, protocols: ['http', 'https', 'mailto', 'tel'] } })],
    content: value,
    editable: !disabled,
    editorProps: { attributes: { id, role: 'textbox', 'aria-multiline': 'true', 'aria-labelledby': labelledBy, ...(describedBy && { 'aria-describedby': describedBy }), class: 'prose min-h-32 px-3 py-2 outline-none whitespace-pre-wrap' } },
    onUpdate: ({ editor }) => {
      current.current = editor.isEmpty ? '' : editor.getHTML()
      onChange(current.current || null)
    },
  })
  const state = useEditorState({
    editor,
    selector: ({ editor }) => ({
      bold: editor.isActive('bold'), italic: editor.isActive('italic'), strike: editor.isActive('strike'), code: editor.isActive('code'),
      h2: editor.isActive('heading', { level: 2 }), h3: editor.isActive('heading', { level: 3 }), bullet: editor.isActive('bulletList'),
      ordered: editor.isActive('orderedList'), quote: editor.isActive('blockquote'), link: editor.isActive('link'),
    }),
  })

  // The value changed from outside, for example by a rule of the form.
  useEffect(() => {
    if (value === current.current || editor.isDestroyed) return
    current.current = value
    editor.commands.setContent(value, { emitUpdate: false })
  }, [value, editor])

  const run = () => editor.chain().focus()
  const link = () => {
    const old = editor.getAttributes('link').href as string | undefined
    const next = prompt(t('Address of the link'), old ?? 'https://')
    if (next === null) return
    if (next === '') run().unsetLink().run()
    else run().extendMarkRange('link').setLink({ href: next }).run()
  }
  const tools = [
    { label: 'Bold', Icon: Bold, on: state.bold, run: () => run().toggleBold().run() },
    { label: 'Italic', Icon: Italic, on: state.italic, run: () => run().toggleItalic().run() },
    { label: 'Strikethrough', Icon: Strikethrough, on: state.strike, run: () => run().toggleStrike().run() },
    { label: 'Large heading', Icon: Heading2, on: state.h2, run: () => run().toggleHeading({ level: 2 }).run() },
    { label: 'Small heading', Icon: Heading3, on: state.h3, run: () => run().toggleHeading({ level: 3 }).run() },
    { label: 'List', Icon: List, on: state.bullet, run: () => run().toggleBulletList().run() },
    { label: 'Numbered list', Icon: ListOrdered, on: state.ordered, run: () => run().toggleOrderedList().run() },
    { label: 'Quote', Icon: Quote, on: state.quote, run: () => run().toggleBlockquote().run() },
    { label: 'Code', Icon: Code, on: state.code, run: () => run().toggleCode().run() },
    { label: 'Link', Icon: Link, on: state.link, run: link },
    { label: 'Undo', Icon: Undo2, run: () => run().undo().run() },
    { label: 'Redo', Icon: Redo2, run: () => run().redo().run() },
  ]

  return (
    <div className={cx('rounded-lg border bg-surface focus-within:outline-2 focus-within:outline-accent', invalid ? 'border-danger' : 'border-control', disabled && 'bg-hover')}>
      {!disabled && (
        <div role="group" aria-label={t('Formatting')} className="flex flex-wrap gap-0.5 border-b border-line p-1">
          {tools.map(({ label, Icon, on, run }) => (
            <button key={label} type="button" title={t(label)} aria-label={t(label)} aria-pressed={on} onClick={run} className={cx('flex size-7 items-center justify-center rounded', on ? 'bg-accent/15 text-accent' : 'text-muted hover:bg-hover hover:text-ink')}>
              <Icon aria-hidden className="size-4" />
            </button>
          ))}
        </div>
      )}
      <EditorContent editor={editor} />
    </div>
  )
}
