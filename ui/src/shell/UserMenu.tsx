import { Bot, ChevronsUpDown, KeyRound, Laptop, LogOut, Moon, Rows3, Rows4, Sun } from 'lucide-react'
import { useEffect, type ReactNode } from 'react'
import type { Meta } from '../api'
import { Link } from '../lib/router'
import { useStored } from '../lib/store'
import { cx, t } from '../lib/text'
import { Icon, Popover } from '../ui/parts'

const themes = [
  { name: 'system', label: 'Same as this device', Icon: Laptop },
  { name: 'light', label: 'Light', Icon: Sun },
  { name: 'dark', label: 'Dark', Icon: Moon },
]
const densities = [
  { name: 'normal', label: 'Normal', Icon: Rows3 },
  { name: 'compact', label: 'Compact', Icon: Rows4 },
]

/** The server writes the page in the new language, so the page loads again. */
function speak(code: string) {
  document.cookie = `kalvato-language=${code}; path=/; max-age=31536000; samesite=lax${location.protocol === 'https:' ? '; secure' : ''}`
  location.reload()
}

async function signOut(url: string) {
  await fetch(url, { method: 'POST', headers: { 'X-Kalvato': '1' } })
  location.assign(document.baseURI)
}

const itemClass = 'flex min-h-9 w-full items-center gap-2.5 rounded-md px-2.5 text-start outline-offset-[-2px] hover:bg-hover'

/** The name of the person, the look of the panel, and the links of the app. */
export function UserMenu({ meta }: { meta: Meta }) {
  const [theme, setTheme] = useStored('theme', 'system')
  const [density, setDensity] = useStored('density', meta.compact ? 'compact' : 'normal')
  const [keys, setKeys] = useStored('keys', 'on')
  useEffect(() => {
    document.documentElement.dataset.theme = theme
    document.documentElement.dataset.density = density
  }, [theme, density])
  return (
    <Popover
      look="quiet"
      className="min-w-0 flex-1 justify-start! px-2!"
      button={(
        <>
          <span className="truncate font-normal text-ink">{meta.user ?? t('Settings')}</span>
          <ChevronsUpDown aria-hidden className="ms-auto size-3.5 shrink-0" />
        </>
      )}
    >
      {(close) => (
        <div className="w-64 p-1.5">
          <Choices label={t('Theme')} value={theme} items={themes} onChange={setTheme} />
          <Choices label={t('Rows')} value={density} items={densities} onChange={setDensity} />
          <label className="flex min-h-10 items-center px-2.5 py-1">
            <span className="me-auto text-muted">{t('Single-key shortcuts')}</span>
            <input type="checkbox" checked={keys === 'on'} onChange={(event) => setKeys(event.target.checked ? 'on' : 'off')} className="size-4 accent-solid" />
          </label>
          {meta.languages.length > 1 && (
            <label className="flex items-center gap-2 px-2.5 py-1">
              <span className="me-auto text-muted">{t('Language')}</span>
              <select className="field w-32!" value={meta.language} onChange={(event) => speak(event.target.value)}>
                {meta.languages.map((item) => <option key={item.code} value={item.code} lang={item.code}>{item.name}</option>)}
              </select>
            </label>
          )}
          {((meta.hasAgents && !meta.account?.actBack) || meta.userMenu.length > 0) && (
            <ul className="mt-1.5 border-t border-line pt-1.5">
              {meta.hasAgents && !meta.account?.actBack && <li><Link to="-/agents" onClick={close} className={itemClass}><Bot aria-hidden className="size-4 text-muted" />{t('Agents')}</Link></li>}
              {meta.userMenu.map((item) => {
                const content = <><Icon name={item.icon ?? 'arrow-up-right'} className="text-muted" />{item.label}</>
                return (
                  <li key={item.name}>
                    {item.isExternal || item.newTab
                      ? <a href={item.name} target={item.newTab ? '_blank' : undefined} rel="noreferrer" className={itemClass}>{content}</a>
                      : <Link to={item.name} onClick={close} className={itemClass}>{content}</Link>}
                  </li>
                )
              })}
            </ul>
          )}
          {meta.account && (
            <ul className="mt-1.5 border-t border-line pt-1.5">
              {!meta.account.actBack && <li><a href={`${meta.account.address}?returnUrl=${encodeURIComponent(location.pathname)}`} className={itemClass}><KeyRound aria-hidden className="size-4 text-muted" />{t('Your account')}</a></li>}
              <li><button type="button" onClick={() => void signOut(meta.account!.signOut)} className={itemClass}><LogOut aria-hidden className="size-4 text-muted" />{t('Sign out')}</button></li>
            </ul>
          )}
        </div>
      )}
    </Popover>
  )
}

function Choices({ label, value, items, onChange }: { label: string; value: string; items: { name: string; label: string; Icon: (props: { className: string }) => ReactNode }[]; onChange: (name: string) => void }) {
  return (
    <fieldset className="flex items-center gap-2 px-2.5 py-1">
      <legend className="float-start me-auto text-muted">{label}</legend>
      <div className="flex gap-0.5">
        {items.map(({ name, label: text, Icon: Current }) => (
          <label key={name} title={t(text)} className={cx('flex size-8 cursor-pointer items-center justify-center rounded-md has-focus-visible:outline-2 has-focus-visible:outline-accent', value === name ? 'bg-ink/8 text-ink' : 'text-muted hover:bg-hover')}>
            <input type="radio" name={label} checked={value === name} onChange={() => onChange(name)} className="sr-only" />
            <Current className="size-4" />
            <span className="sr-only">{t(text)}</span>
          </label>
        ))}
      </div>
    </fieldset>
  )
}
