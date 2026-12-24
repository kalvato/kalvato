// Collects every text that people see and writes translations/en.json, the file that translators start from.
// "node texts.mjs --check" only compares, and also looks for mistakes in the other files.
import { globSync, readdirSync, readFileSync, writeFileSync } from 'node:fs'

const root = new URL('..', import.meta.url)
const read = (path) => readFileSync(new URL(path.replaceAll('\\', '/'), root), 'utf8')
const files = (pattern) => globSync(pattern, { cwd: root })
const texts = new Set()
const js = String.raw`'((?:[^'\\]|\\.)*)'`
const add = (text) => texts.add(text.replaceAll("\\'", "'").replaceAll('\\"', '"'))

for (const file of files('ui/src/**/*.{ts,tsx}')) {
  for (const line of read(file).split('\n')) {
    // A call can choose between texts: t(isOpen ? 'Close' : 'Open').
    for (const call of line.matchAll(/\bt\(((?:[^()']|'(?:[^'\\]|\\.)*')*)/g)) {
      const first = call[1].split(/',\s*\{/)[0] + (/',\s*\{/.test(call[1]) ? "'" : '')
      for (const match of first.matchAll(new RegExp(`(?:^|[?:]\\s*|\\?\\?\\s*)${js}`, 'g'))) add(match[1])
    }
    for (const match of line.matchAll(new RegExp(`(?:\\blabel: |ApiError\\()${js}`, 'g'))) add(match[1])
    // Lines marked with "texts" hold texts that are translated somewhere else.
    if (line.endsWith('// texts')) for (const match of line.matchAll(new RegExp(`(?::|,) ${js}`, 'g'))) if (/^[A-Z]| |^contains$|^is$/.test(match[1])) add(match[1])
  }
}

const isMessage = /^(?:[A-Z][^"]* [^"]*|\{\w+\}[^"]* [^"]*|'\{\w+\}'[^"]* [^"]*)$/
for (const file of files('src/{Kalvato.Core,Kalvato.Ask,Kalvato.AspNetCore,Kalvato.EntityFrameworkCore,Kalvato.Identity,Kalvato.Sql}/**/*.cs').filter((file) => !/[\\/](obj|bin)[\\/]/.test(file))) {
  const code = read(file).replace(/^\s*\/\/.*$/gm, '')
  // Messages reach the user through Text.Get, through an exception, or as the result of a check.
  const places = /Text\.(?:Get|Inside)\([^"();]*?|KalvatoException\.\w+\(|FailureReason\.\w+, |message = |problem = |(?:return|\?|:|=>) \(?|\] = \[/.source
  for (const match of code.matchAll(new RegExp(`(?:${places})"((?:[^"\\\\]|\\\\.)*)"`, 'g'))) {
    const at = code.lastIndexOf('\n', match.index)
    const statement = code.slice(Math.max(0, code.lastIndexOf(';', match.index)), match.index)
    if (isMessage.test(match[1]) && !/ConfigurationException|Log(?:Error|Warning)|ArgumentException/.test(statement + code.slice(at, match.index)) && !/\b(?:SELECT|INSERT|UPDATE|DELETE|select|from|update|insert|null|NULL)\b .*(?:[=(]|from|where)/.test(match[1])) add(match[1])
  }
}
// The sign-in pages are written on the server. There, every text is an argument of one of these methods.
for (const line of ['', '.Email'].flatMap((part) => read(`src/Kalvato.Identity/IdentityPages${part}.cs`).split('\n'))) {
  const calls = [/\.Say\("[^"]*", (.*)/, /\.Submit\((.*)/, /\.Input\("\w+", (.*)/, /\.Page\([^"]*(".*)/, /Text\.Get\((.*)/, /const string (?:Expired|Refused|Wrong\w+|DeadLink|NoEmail) = (.*)/, /(?:Link|EmailPage|PasswordPage|SentPage)\((.*)/, /WrongCode|This recovery code (.*)/]
  if (!calls.some((call) => call.test(line))) continue
  for (const match of line.matchAll(/"((?:[^"\\]|\\.)*)"/g)) if (/^[A-Z][A-Za-z ,.:?'{}-]+$/.test(match[1])) add(match[1])
}
// The pages for users and roles, and those for other sign-in services: every text with a capital, except messages for developers and the log.
for (const line of ['UserPages', 'IdentityPages.External'].flatMap((name) => read(`src/Kalvato.Identity/${name}.cs`).split('\n'))) {
  if (/ConfigurationException|Log\(|CreateLogger|LoggerMessage|^\s*\/\//.test(line)) continue
  for (const match of line.matchAll(/"((?:[^"\\]|\\.)*)"/g)) if (/^(?:[A-Z]|\{name\} )[A-Za-z ,.:?'{}-]*$/.test(match[1]) && !/Kalvato/.test(match[1])) add(match[1])
}
for (const text of ['Yes', 'No', 'None', 'Other']) add(text)

const sorted = [...texts].sort((a, b) => a.localeCompare(b, 'en'))
const content = JSON.stringify(Object.fromEntries(sorted.map((text) => [text, text])), null, 2) + '\n'
const problems = []
if (process.argv.includes('--check')) {
  if (read('translations/en.json').replaceAll('\r\n', '\n') !== content) problems.push('en.json is out of date. Run "npm run texts" in the ui folder.')
} else {
  writeFileSync(new URL('translations/en.json', root), content)
}

const places = (text) => [...text.matchAll(/\{\w+\}/g)].map(String).sort().join()
for (const file of readdirSync(new URL('translations/', root)).filter((name) => name.endsWith('.json') && name !== 'en.json')) {
  const words = JSON.parse(read(`translations/${file}`))
  const missing = sorted.filter((text) => !words[text])
  if (missing.length) problems.push(`${file} misses ${missing.length} texts:\n  ${missing.join('\n  ')}`)
  for (const [text, translated] of Object.entries(words)) {
    if (!texts.has(text)) problems.push(`${file} translates a text that is gone: ${text}`)
    else if (places(text) !== places(translated)) problems.push(`${file} needs the same names in braces: ${text}`)
  }
}
console.log(problems.join('\n') || `${sorted.length} texts, no problems.`)
process.exitCode = problems.length ? 1 : 0
