import '@fontsource-variable/manrope'
import './kiosk.css'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './App'

// Kiosk je ekran na dodir u javnom prostoru: bez menija na dug pritisak, bez prevlačenja slika i teksta.
window.addEventListener('contextmenu', (event) => event.preventDefault())
window.addEventListener('dragstart', (event) => event.preventDefault())

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
