import { defineConfig } from '@playwright/test'
export default defineConfig({
  testDir: 'test',
  testMatch: '*.spec.ts',
  use: {
    baseURL: 'http://127.0.0.1:4193/ai/',
    launchOptions: { executablePath: process.env.CHROMIUM_PATH || undefined },
  },
  webServer: {
    command: 'npm run preview -- --port 4193 --strictPort',
    url: 'http://127.0.0.1:4193/ai/',
  },
})
