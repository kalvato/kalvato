/** The English text is the key, so the code reads well and a missing translation still shows something useful. */
const words: Record<string, string> = JSON.parse(document.getElementById('kalvato-words')?.textContent ?? '{}')
const language = document.documentElement.lang || 'en'

export function t(text: string, values?: Record<string, string | number>) {
  const found = words[text] || text
  return values ? found.replace(/\{(\w+)\}/g, (all, name) => (name in values ? String(values[name]) : all)) : found
}

/** Someone in London and someone in New York both read English, but they write dates in different ways. */
const region = navigator.languages.find((item) => item.split('-')[0] === language.split('-')[0])
export const locale = () => (language.includes('-') ? language : region ?? language)

/** A label inside a sentence. English uses small letters there, other languages keep the label as it is. */
export const inside = (label: string) => (language.startsWith('en') ? label.toLowerCase() : label)

export const cx = (...names: (string | false | null | undefined)[]) => names.filter(Boolean).join(' ')
