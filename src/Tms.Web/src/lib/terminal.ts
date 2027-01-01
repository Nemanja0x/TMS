// Podešavanja terminala na ekranu: vreme termina i izveštaja se prikazuje po satu terminala, ne po satu računara korisnika.
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import type { TerminalSettings } from '../api/types'
import { locale } from '../i18n'

export const useTerminal = () => useQuery({ queryKey: ['terminal'], queryFn: () => api<TerminalSettings>('GET', '/terminal') })

/** Bez zone u podešavanjima se koristi zona računara, koji je tada u istoj zoni kao i servis. */
const zoned = (zone: string | null | undefined, options: Intl.DateTimeFormatOptions) => ({ ...options, timeZone: zone || undefined })

export const terminalTime = (iso: string, zone?: string | null) => new Date(iso).toLocaleTimeString(locale(), zoned(zone, { hour: '2-digit', minute: '2-digit' }))
export const terminalDateTime = (iso: string | null | undefined, zone?: string | null) =>
  iso ? new Date(iso).toLocaleString(locale(), zoned(zone, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })) : '–'

/** Današnji dan na terminalu, kao yyyy-mm-dd, pomeren za `offset` dana. */
export function terminalDay(zone?: string | null, offset = 0): string {
  const day = new Date(new Date().toLocaleDateString('en-CA', zoned(zone, { year: 'numeric', month: '2-digit', day: '2-digit' })) + 'T00:00:00Z')
  day.setUTCDate(day.getUTCDate() + offset)
  return day.toISOString().slice(0, 10)
}
