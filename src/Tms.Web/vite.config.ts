import { rmSync } from 'node:fs'
import { resolve } from 'node:path'
import react from '@vitejs/plugin-react'
import type { Plugin } from 'vite'
import { defineConfig } from 'vitest/config'

const outDir = '../Tms.Api/wwwroot'

/**
 * Pre builda briše samo ono što ovaj build pravi. Ceo folder se ne prazni jer u njemu živi i kiosk za vozače
 * (wwwroot/kiosk, pravi ga src/Tms.Kiosk); tako redosled kojim se dve aplikacije grade nije bitan.
 */
function cleanOwnOutput(): Plugin {
  return {
    name: 'tms-clean-own-output',
    apply: 'build',
    buildStart() {
      for (const own of ['assets', 'index.html']) rmSync(resolve(import.meta.dirname, outDir, own), { recursive: true, force: true })
    },
  }
}

// Web ekrane služi isti ASP.NET servis koji ima i API: build ide pravo u njegov wwwroot.
// U razvoju Vite služi ekrane, a pozive /api prosleđuje servisu na 5080, pa kolačić prijave radi isto kao u produkciji.
export default defineConfig({
  base: '/',
  plugins: [react(), cleanOwnOutput()],
  // Ekrani se koriste u mreži terminala, pa je jedan paket od oko 600 kB u redu; granica upozorenja je podignuta da build ne bude bučan.
  build: { outDir, emptyOutDir: false, chunkSizeWarningLimit: 900 },
  server: { proxy: { '/api': 'http://localhost:5080' } },
  test: { environment: 'jsdom', setupFiles: './src/test/setup.ts', css: false },
})
