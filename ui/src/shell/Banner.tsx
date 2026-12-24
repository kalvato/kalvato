import { useQuery } from '@tanstack/react-query'
import { X } from 'lucide-react'
import { request, type Banner as Data } from '../api'
import { Link } from '../lib/router'
import { useStored } from '../lib/store'
import { t } from '../lib/text'
import { Button } from '../ui/parts'

/** A message of the app at the top of every page. */
export function Banner() {
  const { data } = useQuery({ queryKey: ['banner'], queryFn: ({ signal }) => request<{ banner?: Data }>('GET', 'banner', undefined, signal), refetchInterval: 60_000 })
  const [closed, setClosed] = useStored('banner', '')
  const banner = data?.banner
  if (!banner || (banner.canClose && closed === banner.text)) return null
  const style = 'rounded font-medium underline underline-offset-2'
  const label = banner.linkLabel ?? t('Read more')
  return (
    <section aria-label={t('Announcement')} className={`tone-${banner.tone} -mx-4 -mt-4 mb-4 flex min-h-11 items-center gap-3 border-b border-(--tone)/30 bg-(--tone)/8 px-4 py-1.5 sm:-mx-8 sm:-mt-6 sm:mb-6 sm:px-8`}>
      <p dir="auto" className="min-w-0 flex-1 wrap-anywhere">
        {banner.text}{' '}
        {banner.link && (/^(https?:)?\//.test(banner.link) ? <a href={banner.link} className={style}>{label}</a> : <Link to={banner.link} className={style}>{label}</Link>)}
      </p>
      {banner.canClose && <Button look="quiet" square aria-label={t('Close this message')} onClick={() => setClosed(banner.text)}><X aria-hidden className="size-4" /></Button>}
    </section>
  )
}
