import { useEffect } from 'react'

let brand = document.title

export function setBrand(name: string) {
  brand = name
}

/** The title of the browser tab. */
export function useTitle(title: string | undefined) {
  useEffect(() => {
    document.title = title ? `${title} | ${brand}` : brand
  }, [title])
}
