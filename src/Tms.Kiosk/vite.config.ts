import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Kiosk je posebna aplikacija koju služi isti servis, na adresi /kiosk/: build ide u wwwroot/kiosk servisa.
// U razvoju Vite služi kiosk, a pozive /api prosleđuje servisu na 5080.
export default defineConfig({
  base: '/kiosk/',
  plugins: [react()],
  build: { outDir: '../Tms.Api/wwwroot/kiosk', emptyOutDir: true },
  server: { port: 5174, proxy: { '/api': 'http://localhost:5080' } },
  test: { environment: 'jsdom', setupFiles: './src/test/setup.ts', css: false },
})
