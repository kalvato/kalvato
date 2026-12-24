/** The English text is the key, so the code reads well and a missing translation still shows something useful. */
let words: Record<string, string> = {}

export function setWords(next: Record<string, string>) {
  words = next
}

export function t(text: string, values?: Record<string, string | number>) {
  const found = words[text] ?? text
  return values ? found.replace(/\{(\w+)\}/g, (all, name) => (name in values ? String(values[name]) : all)) : found
}

export const locale = () => document.documentElement.dataset.locale || undefined

export const cx = (...names: (string | false | null | undefined)[]) => names.filter(Boolean).join(' ')
