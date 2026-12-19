import { defineConfig } from 'vite'
import { resolve } from 'node:path'
export default defineConfig(({ mode }) => ({
  plugins:
    mode === 'live'
      ? [
          {
            name: 'live-entry',
            transformIndexHtml: {
              order: 'pre',
              handler: (html) =>
                html
                  .replace('/src/main.tsx', '/src/live.tsx')
                  .replace('모의 환경', '실서비스 상태'),
            },
          },
        ]
      : [],
  root: 'apps/portal',
  base: '/ai/',
  build: {
    outDir: resolve(mode === 'live' ? 'dist-live' : 'dist'),
    emptyOutDir: true,
  },
  server: {
    fs: {
      allow: [resolve('apps'), resolve('docs/phase1'), resolve('node_modules')],
    },
  },
}))
