// Stari ekrani su bili jedna strana sa adresama oblika /#nalozi. Sačuvana takva adresa vodi na isti ekran na novoj adresi.
const SCREENS = ['pregled', 'nalozi', 'red', 'vozac', 'monitor', 'zalihe', 'porudzbine', 'maticni', 'simulator', 'dnevnik', 'korisnici']

/** Nova adresa za staru (/#nalozi → /nalozi), ili null ako adresa nije stara adresa ekrana. */
export function fromLegacyAddress(pathname: string, hash: string): string | null {
  const screen = hash.slice(1)
  return pathname === '/' && SCREENS.includes(screen) ? '/' + screen : null
}
