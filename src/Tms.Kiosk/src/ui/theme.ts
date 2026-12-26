// Dve teme kioska; izbor se pri postavljanju čuva u ovom pregledaču. Svetla je podrazumevana (čekaonica je osvetljen prostor).
export type Theme = 'light' | 'dark'
const NAME = 'tms-kiosk-tema'

export function readTheme(): Theme {
  try {
    return window.localStorage.getItem(NAME) === 'dark' ? 'dark' : 'light'
  } catch {
    return 'light'
  }
}

export function applyTheme(theme: Theme) {
  document.documentElement.dataset.theme = theme
  try {
    window.localStorage.setItem(NAME, theme)
  } catch {
    // Bez trajnog skladišta tema važi dok se strana ne zatvori.
  }
}
