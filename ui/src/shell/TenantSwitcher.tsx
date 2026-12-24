import { useQuery } from '@tanstack/react-query'
import { Check, ChevronsUpDown } from 'lucide-react'
import { useState } from 'react'
import { request, type Meta, type Tenant } from '../api'
import { cx, t } from '../lib/text'
import { Popover, useDelayed } from '../ui/parts'

/** The address of the same panel for another tenant. */
const addressOf = (tenant: Tenant) => new URL(`../~${encodeURIComponent(tenant.key)}/`, document.baseURI).href

/** Shows whose records are on the page, and leads to the others. */
export function TenantSwitcher({ meta }: { meta: Meta }) {
  if (!meta.tenant) return null
  if (!meta.hasOtherTenants) return <p className="truncate px-5 pb-3 text-muted">{meta.tenant.title}</p>
  return (
    <div className="px-3 pb-2">
      <Popover
        className="w-full justify-start! px-2!"
        button={(
          <>
            <span className="sr-only">{meta.tenantLabel}: </span>
            <span className="truncate">{meta.tenant.title}</span>
            <ChevronsUpDown aria-hidden className="ms-auto size-3.5 shrink-0 text-muted" />
          </>
        )}
      >
        {() => <Tenants current={meta.tenant!} label={meta.tenantLabel ?? ''} />}
      </Popover>
    </div>
  )
}

function Tenants({ current, label }: { current: Tenant; label: string }) {
  const [search, setSearch] = useState('')
  const wanted = useDelayed(search)
  const { data = [], isPending } = useQuery({
    queryKey: ['tenants', wanted],
    queryFn: ({ signal }) => request<Tenant[]>('GET', `tenants?search=${encodeURIComponent(wanted)}`, undefined, signal),
    placeholderData: (last) => last,
  })
  return (
    <div className="w-64 p-1.5">
      {(data.length > 8 || search) && <input type="search" autoFocus value={search} onChange={(event) => setSearch(event.target.value)} aria-label={t('Search')} placeholder={t('Search')} className="field mb-1.5 w-full" />}
      {!isPending && data.length === 0 && <p className="px-2.5 py-2 text-muted">{t('Nothing was found.')}</p>}
      <ul aria-label={label} className="max-h-80 overflow-y-auto">
        {data.map((tenant) => {
          const isCurrent = tenant.key === current.key
          return (
            <li key={tenant.key}>
              {/* A full page load, so that nothing of the last tenant stays in memory. */}
              <a href={addressOf(tenant)} aria-current={isCurrent || undefined} className={cx('flex min-h-9 items-center gap-2 rounded-md px-2.5 outline-offset-[-2px] hover:bg-hover', isCurrent && 'font-medium')}>
                <span className="truncate">{tenant.title}</span>
                {isCurrent && <Check aria-hidden className="ms-auto size-4 shrink-0 text-accent" />}
              </a>
            </li>
          )
        })}
      </ul>
    </div>
  )
}
