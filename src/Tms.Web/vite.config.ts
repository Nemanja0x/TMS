import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Web ekrane služi isti ASP.NET servis koji ima i API: build ide pravo u njegov wwwroot.
// U razvoju Vite služi ekrane, a pozive /api prosleđuje servisu na 5080, pa kolačić prijave radi isto kao u produkciji.
export default defineConfig({
  base: '/',
  plugins: [react()],
  // Ekrani se koriste u mreži terminala, pa je jedan paket od oko 600 kB u redu; granica upozorenja je podignuta da build ne bude bučan.
  build: { outDir: '../Tms.Api/wwwroot', emptyOutDir: true, chunkSizeWarningLimit: 900 },
  server: { proxy: { '/api': 'http://localhost:5080' } },
  test: { environment: 'jsdom', setupFiles: './src/test/setup.ts', css: false },
})
