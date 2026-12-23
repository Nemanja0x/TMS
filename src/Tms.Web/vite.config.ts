import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Novi web ekrani žive pod /app istog ASP.NET servisa: build ide pravo u njegov wwwroot/app.
// U razvoju Vite služi ekrane, a pozive /api prosleđuje servisu na 5080, pa kolačić prijave radi isto kao u produkciji.
export default defineConfig({
  base: '/app/',
  plugins: [react()],
  // Ekrani se koriste u mreži terminala, pa je jedan paket od oko 600 kB u redu; granica upozorenja je podignuta da build ne bude bučan.
  build: { outDir: '../Tms.Api/wwwroot/app', emptyOutDir: true, chunkSizeWarningLimit: 900 },
  server: { proxy: { '/api': 'http://localhost:5080' } },
  test: { environment: 'jsdom', setupFiles: './src/test/setup.ts', css: false },
})
