// Prikaz brojeva, vremena i statusa. Isto kao na starim ekranima, da se vrednosti mogu porediti jedan-na-jedan.

export const fmt = (n: number | string | null | undefined, digits = 0): string =>
  n === null || n === undefined || n === '' ? '–' : Number(n).toLocaleString('sr-Latn-RS', { maximumFractionDigits: digits })

export const dt = (s: string | null | undefined): string =>
  s
    ? new Date(s).toLocaleString('sr-Latn-RS', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' })
    : '–'

export type Tone = '' | 'ok' | 'warn' | 'bad' | 'info'

/** Naziv i boja za svaki status koji servis vraća (nalog, segment, red čekanja, poruka ka ERP-u). */
export const STATUS: Record<string, [label: string, tone: Tone]> = {
  Created: ['Kreirano', ''],
  InProgress: ['U toku', 'info'],
  PartiallyLoaded: ['Delimično utovareno', 'warn'],
  Loaded: ['Utovareno', 'ok'],
  Processed: ['Obrađeno', 'ok'],
  Error: ['Greška', 'bad'],
  Cancelled: ['Poništeno', 'bad'],
  Waiting: ['Čeka', 'warn'],
  Called: ['Pozvan', 'ok'],
  Entered: ['Ušao', 'info'],
  AtBay: ['Na ostrvu', 'info'],
  Loading: ['Utovar u toku', 'info'],
  DocumentsIssued: ['Dokumenta izdata', 'ok'],
  Completed: ['Završeno', 'ok'],
  Pending: ['Čeka', ''],
  Active: ['Toči se', 'info'],
  Partial: ['Delimično', 'warn'],
  Done: ['Gotovo', 'ok'],
  Valid: ['Važeći', 'ok'],
  Sent: ['Poslato', 'ok'],
  Failed: ['Neuspelo', 'bad'],
}

export const statusLabel = (status: string): string => STATUS[status]?.[0] ?? status
