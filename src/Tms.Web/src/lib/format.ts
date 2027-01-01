// Prikaz brojeva, vremena i statusa, isti na svim ekranima.
import { locale, t } from '../i18n'

export const fmt = (n: number | string | null | undefined, digits = 0): string =>
  n === null || n === undefined || n === '' ? '–' : Number(n).toLocaleString(locale(), { maximumFractionDigits: digits })

/** Iznos novca, uvek na dve decimale. */
export const money = (n: number): string => n.toLocaleString(locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 })

export const dt = (s: string | null | undefined): string =>
  s
    ? new Date(s).toLocaleString(locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' })
    : '–'

export type Tone = '' | 'ok' | 'warn' | 'bad' | 'info'

/** Naziv i boja za svaki status koji servis vraća (nalog, segment, red čekanja, poruka ka ERP-u). */
export const STATUS: Record<string, [label: string, tone: Tone]> = {
  Created: [t('Kreirano'), ''],
  InProgress: [t('U toku'), 'info'],
  PartiallyLoaded: [t('Delimično utovareno'), 'warn'],
  Loaded: [t('Utovareno'), 'ok'],
  Processed: [t('Obrađeno'), 'ok'],
  Error: [t('Greška'), 'bad'],
  Cancelled: [t('Poništeno'), 'bad'],
  Waiting: [t('Čeka'), 'warn'],
  Called: [t('Pozvan'), 'ok'],
  Entered: [t('Ušao'), 'info'],
  AtBay: [t('Na ostrvu'), 'info'],
  Loading: [t('Utovar u toku'), 'info'],
  DocumentsIssued: [t('Dokumenta izdata'), 'ok'],
  Completed: [t('Završeno'), 'ok'],
  Pending: [t('Čeka'), ''],
  Active: [t('Toči se'), 'info'],
  Partial: [t('Delimično'), 'warn'],
  Done: [t('Gotovo'), 'ok'],
  Valid: [t('Važeći'), 'ok'],
  Sent: [t('Poslato'), 'ok'],
  Failed: [t('Neuspelo'), 'bad'],
}

export const statusLabel = (status: string): string => STATUS[status]?.[0] ?? status
