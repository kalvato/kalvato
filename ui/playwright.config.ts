import { defineConfig } from '@playwright/test'

/** Runs against the sample shop. Start it first, and pass its address in KALVATO_URL. */
export default defineConfig({
  testDir: 'e2e',
  fullyParallel: true,
  workers: 3,
  retries: 0,
  timeout: 40_000,
  use: {
    baseURL: process.env.KALVATO_URL ?? 'http://localhost:5080/admin/',
    // A browser that is already installed, such as msedge or chrome.
    channel: process.env.KALVATO_BROWSER,
    viewport: { width: 1360, height: 860 },
    // Colors that are still fading would look like bad contrast.
    contextOptions: { reducedMotion: 'reduce' },
  },
})
