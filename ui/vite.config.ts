import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  // Relative addresses, so the panel works under any path. The server fills in <base>.
  base: './',
  plugins: [react(), tailwindcss()],
  publicDir: false,
  build: {
    // Inlined files would need "data:" in the content security policy.
    assetsInlineLimit: 0,
    modulePreload: { polyfill: false },
  },
})
