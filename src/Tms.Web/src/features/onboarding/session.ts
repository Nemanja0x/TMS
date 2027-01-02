// Vežba koja je u toku u ovoj kartici pregledača. Dok traje, svaki zahtev nosi njen broj, pa ga servis izvršava u probnom terminalu.
const KEY = 'tms-training'

export const trainingId = (): number | null => Number(window.sessionStorage.getItem(KEY)) || null
export const trainingHeader = (): Record<string, string> => {
  const id = trainingId()
  return id ? { 'X-Tms-Training': String(id) } : {}
}
/** Strana se učitava iznova da na njoj ne ostane nijedan podatak drugog terminala. */
export function switchTraining(id: number | null, to: string) {
  if (id) window.sessionStorage.setItem(KEY, String(id))
  else window.sessionStorage.removeItem(KEY)
  window.location.assign(to)
}
/** Dokumenti se otvaraju običnom vezom, koja ne nosi zaglavlje; broj vežbe se zato dodaje u adresu. */
export function trainingLink(href: string, id: number): string {
  return href.startsWith('/api/') && !/[?&]training=/.test(href) ? `${href}${href.includes('?') ? '&' : '?'}training=${id}` : href
}
