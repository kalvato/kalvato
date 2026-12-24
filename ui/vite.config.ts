import { readdirSync, readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join } from 'node:path'
import { pathToFileURL } from 'node:url'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig, type Plugin } from 'vite'

/** Writes every Lucide icon to icons.json. The server sends single icons from it, so none of them add to the first load. */
function icons(): Plugin {
  return {
    name: 'kalvato-icons',
    apply: 'build',
    async generateBundle() {
      const folder = join(dirname(createRequire(import.meta.url).resolve('lucide-react/package.json')), 'dist/esm/icons')
      const result: Record<string, string> = {}
      for (const file of readdirSync(folder).filter((name) => name.endsWith('.mjs') && name !== 'index.mjs')) {
        let { __iconData } = await import(pathToFileURL(join(folder, file)).href)
        // An icon that got a new name keeps a file under the old one, which only points to the new file.
        const target = !__iconData && /from ['"]\.\/([\w-]+\.mjs)['"]/.exec(readFileSync(join(folder, file), 'utf8'))?.[1]
        if (target) ({ __iconData } = await import(pathToFileURL(join(folder, target)).href))
        if (!__iconData) continue
        result[file.slice(0, -4)] = (__iconData.node as [string, Record<string, string>][])
          .map(([tag, attributes]) => {
            const text = Object.entries(attributes).filter(([name]) => name !== 'key')
            return `<${tag}${text.map(([name, value]) => ` ${name}="${value}"`).join('')}/>`
          })
          .join('')
      }
      this.emitFile({ type: 'asset', fileName: 'icons.json', source: JSON.stringify(result) })
    },
  }
}

export default defineConfig({
  // Relative addresses, so the panel works under any path. The server fills in <base>.
  base: './',
  plugins: [react(), tailwindcss(), icons()],
  publicDir: false,
  build: {
    // Inlined files would need "data:" in the content security policy.
    assetsInlineLimit: 0,
    modulePreload: { polyfill: false },
  },
})
