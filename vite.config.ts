import { defineConfig } from 'vite'
import { resolve } from 'node:path'
export default defineConfig({
  root: 'apps/portal',
  base: '/ai/',
  build: { outDir: resolve('dist'), emptyOutDir: true },
  server: {
    fs: {
      allow: [resolve('apps'), resolve('docs/phase1'), resolve('node_modules')],
    },
  },
})
