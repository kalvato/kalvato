import { address } from '../api'
import { t } from './text'

export const isAddress = (value: string) => /^https?:\/\//.test(value)

/** Stored names look like "photos/3f2a...-my-photo.png". */
export const fileName = (value: string) => value.slice(value.lastIndexOf('/') + 1).replace(/^[0-9a-f]{32}-?/, '') || t('File')

export const fileAddress = (source: string, key: string, field: string, value: string, isOneOfSeveral = false) =>
  isAddress(value) ? value : address(`api/${source}/records/${encodeURIComponent(key)}/files/${field}?${isOneOfSeveral ? `file=${encodeURIComponent(value)}` : `v=${encodeURIComponent(value.slice(-44))}`}`)
