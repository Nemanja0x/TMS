// Nazivi i male pomoćne funkcije za ekrane otpremnica.
import type { Option } from '../../components/FieldForm'
import { t } from '../../i18n'
import type { Tone } from '../../lib/format'
import type { HazardData, NoteStatus, Transport } from './types'

export type Values = Record<string, unknown>

export const NOTE: Record<NoteStatus, [string, Tone]> = {
  Draft: [t('nacrt'), 'warn'],
  Sending: [t('šalje se'), 'info'],
  Sent: [t('poslata'), 'info'],
  Received: [t('primljena'), 'info'],
  Accepted: [t('prihvaćena'), 'ok'],
  Partial: [t('delimično prihvaćena'), 'warn'],
  Rejected: [t('odbijena'), 'bad'],
  Error: [t('greška'), 'bad'],
  Paper: [t('papirna'), 'warn'],
  Cancelled: [t('stornirana'), ''],
}
/** Kod ulazne otpremnice „poslata" je ona koja čeka naš prijem. */
export const noteWord = (status: NoteStatus, incoming: boolean): [string, Tone] => (incoming && status === 'Sent' ? [t('čeka prijem'), 'warn'] : NOTE[status])
export const TRANSPORT: Record<Transport, string> = { Own: t('sopstveni prevoz'), Carrier: t('Prevoznik'), ReceiverTransport: t('prevoz primaoca'), PersonalPickup: t('lično preuzimanje'), PersonalDelivery: t('lična dostava') }
/** Podaci o opasnoj robi u jednom redu, bez onoga što nije upisano. */
export const hazardWords = (h: HazardData) =>
  [h.unNumber && 'UN ' + h.unNumber, h.shippingName, h.hazardClass && t('klasa {n}', { n: h.hazardClass }), h.packingGroup && h.packingGroup !== '-' && t('grupa {n}', { n: h.packingGroup }), h.tunnelCode && h.tunnelCode !== '-' && t('tunel {n}', { n: h.tunnelCode })].filter(Boolean).join(', ')
/** Načini koje TMS ume da pošalje. */
export const TRANSPORT_CHOICES: Option[] = (['Carrier', 'Own', 'ReceiverTransport'] as Transport[]).map((k) => [k, TRANSPORT[k]])

/** Zapis sa unutrašnjim delovima u ravna polja forme („from.city") i nazad. */
export function flat(source: object, parts: string[]): Values {
  const out: Values = { ...source }
  for (const part of parts) for (const [k, v] of Object.entries((source as Record<string, object | null>)[part] ?? {})) out[part + '.' + k] = v
  return out
}
export function deep(values: Values): Values {
  const out: Values = {}
  for (const [key, value] of Object.entries(values)) if (!key.includes('.')) out[key] = value
  for (const [key, value] of Object.entries(values)) {
    const [part, field] = key.split('.')
    if (field) out[part] = { ...(out[part] as object | null), [field]: value }
  }
  return out
}
