/// <reference types="vitest/config" />
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      // Same-origin /api/ in `npm run dev`. Host is rewritten to the API; Origin stays the Vite origin.
      '/api': {
        target: 'http://127.0.0.1:5080',
        changeOrigin: true,
        // Clear forwarded headers so a client-supplied value is not passed through; the API does not trust them.
        configure: (proxy) => {
          proxy.on('proxyReq', (proxyReq) => {
            proxyReq.removeHeader('x-forwarded-for')
            proxyReq.removeHeader('x-real-ip')
            proxyReq.removeHeader('forwarded')
          })
        },
      },
    },
  },
  test: {
    environment: 'node',
    include: ['src/**/*.test.{ts,tsx}'],
  },
})
