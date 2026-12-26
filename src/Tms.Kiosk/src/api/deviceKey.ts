// Ključ uređaja se unosi jednom, pri postavljanju kioska, i čuva u ovom pregledaču. Ekran ga posle unosa nikad ne prikazuje.
const NAME = 'tms-kiosk-kljuc'
/** Za pregledač bez trajnog skladišta: ključ tada važi dok se strana ne zatvori. */
let memory: string | null = null

export function readDeviceKey(): string | null {
  try {
    return window.localStorage.getItem(NAME) || null
  } catch {
    return memory
  }
}

export function saveDeviceKey(key: string | null) {
  memory = key
  try {
    if (key) window.localStorage.setItem(NAME, key)
    else window.localStorage.removeItem(NAME)
  } catch {
    // Ostaje u memoriji.
  }
}
