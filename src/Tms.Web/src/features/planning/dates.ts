import { useTerminal, terminalDateTime } from '../../lib/terminal'
import { locale } from '../../i18n'

/** Dan bez vremena, npr. „čet 12.03."; dan dolazi sa servisa po vremenu terminala i ne sme da se pomeri zonom računara. */
export const planDay = (day: string | null | undefined): string =>
  day ? new Date(day + 'T00:00:00Z').toLocaleDateString(locale(), { timeZone: 'UTC', weekday: 'short', day: '2-digit', month: '2-digit' }) : '–'

/** Ispis trenutka po vremenu terminala. */
export function usePlanTime() {
  const zone = useTerminal().data?.timeZone
  return (iso: string | null | undefined) => terminalDateTime(iso, zone)
}
