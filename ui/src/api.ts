export type Meta = { name: string; version: string; status: string }

/** Addresses resolve against <base>, which the server sets to the panel path. */
export async function getMeta(signal?: AbortSignal): Promise<Meta> {
  const response = await fetch(new URL('api/meta', document.baseURI), {
    signal,
    headers: { Accept: 'application/json' },
  })
  if (!response.ok) throw new Error(`The server answered with status ${response.status}.`)
  return response.json()
}
