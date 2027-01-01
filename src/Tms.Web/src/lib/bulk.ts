// Nazivi i pomoćne funkcije za pretovar broda i cevovod.
import type { BatchView, VesselCall } from '../api/types'
import { t } from '../i18n'
import type { Tone } from './format'

export const CALL: Record<VesselCall['status'], [string, Tone]> = {
  Announced: [t('najavljen'), ''],
  Accepted: [t('prihvaćen'), 'info'],
  Berthed: [t('na vezu'), 'warn'],
  Completed: [t('završen pretovar'), 'ok'],
  Departed: [t('isplovio'), 'ok'],
  Cancelled: [t('otkazan'), 'bad'],
}
export const BATCH: Record<BatchView['batch']['status'], [string, Tone]> = { Planned: [t('planirana'), ''], InProgress: [t('u toku'), 'warn'], Completed: [t('završena'), 'ok'], Cancelled: [t('otkazana'), 'bad'] }
export const MOVEMENT: Record<'InProgress' | 'Completed' | 'Reversed' | 'Cancelled', [string, Tone]> = { InProgress: [t('u toku'), 'warn'], Completed: [t('proknjiženo'), 'ok'], Reversed: [t('poništeno'), 'bad'], Cancelled: [t('otkazano'), ''] }
export const PARTY: Record<'Terminal' | 'Vessel' | 'Weather' | 'Other', string> = { Terminal: t('terminal'), Vessel: t('brod'), Weather: t('vreme'), Other: t('drugo') }
export const ANSWER: Record<'Open' | 'Yes' | 'No' | 'NotApplicable', [string, Tone]> = { Open: [t('bez odgovora'), 'warn'], Yes: [t('da'), 'ok'], No: [t('ne'), 'bad'], NotApplicable: [t('ne odnosi se'), ''] }
/** Smer za brod i za cevovod. */
export const CARGO_WAY = { Receipt: t('Istovar'), Dispatch: t('Utovar') }
export const WAY = { Receipt: t('Prijem'), Dispatch: t('Otprema') }
/** Sadašnji trenutak za početnu vrednost polja; poziva se tek na klik. */
export const nowIso = () => new Date().toISOString()
