// Jedini ulaz kioska ka servisu: tri poziva i ništa više.
// Kiosk se servisu javlja ključem uređaja (zaglavlje X-Api-Key) koji ima samo pravo "kiosk". Bez ključa koristi prijavu
// operatera iz istog pregledača (kolačić), da se kiosk može pokazati i probati bez podešavanja.
import { language, t } from '../i18n'
import type { KioskConfirmation, KioskInfo, KioskShipment } from './types'

/** Zašto poziv nije uspeo, svedeno na ono po čemu kiosk bira šta da pokaže. */
export type FailureKind =
  /** Servis ne poznaje ovaj kiosk: nema ključa, ključ nije ispravan ili nema pravo. Rešava serviser, ne vozač. */
  | 'notConnected'
  /** Kartica nije dodeljena nijednom vozilu. */
  | 'unknownCard'
  /** PIN nije ispravan; `left` je broj preostalih pokušaja kada ga servis javi. */
  | 'pinInvalid'
  /** PIN je blokiran; `minutes` je preostalo trajanje blokade kada ga servis javi. */
  | 'pinLocked'
  /** Nalog je u međuvremenu ušao u red (npr. sa drugog kioska). */
  | 'alreadyQueued'
  /** Servis je odbio nalog; `reasons` su razlozi napisani za čoveka. */
  | 'rejected'
  /** Servis se ne javlja ili je vratio grešku koja nije do vozača. */
  | 'unavailable'

export class ApiFailure extends Error {
  readonly kind: FailureKind
  readonly reasons: string[]
  readonly left?: number
  readonly minutes?: number
  constructor(kind: FailureKind, message: string, extra: { reasons?: string[]; left?: number; minutes?: number } = {}) {
    super(message)
    this.name = 'ApiFailure'
    this.kind = kind
    this.reasons = extra.reasons ?? []
    this.left = extra.left
    this.minutes = extra.minutes
  }
}

/** Servis oznake za program piše velikim slovima sa donjom crtom (PIN_INVALID, PIN_LEFT_3); razlozi za čoveka su rečenice. */
const isCode = (detail: string) => /^[A-Z][A-Z0-9]*(_[A-Z0-9]+)+$/.test(detail)
const numberAfter = (details: string[], prefix: string) => {
  const found = details.find((d) => d.startsWith(prefix) && /^\d+$/.test(d.slice(prefix.length)))
  return found ? Number(found.slice(prefix.length)) : undefined
}

/** Prevodi odgovor servisa u razlog koji kiosk razume. Oslanja se na status i oznake, ne na tekst poruke. */
export function toFailure(status: number, body: { error?: string; details?: string[] } | null, call: 'info' | 'checkIn' | 'confirm'): ApiFailure {
  const message = body?.error || t('Greška {status}', { status })
  const details = body?.details ?? []
  const reasons = details.filter((d) => !isCode(d))
  if (details.includes('PIN_LOCKED')) return new ApiFailure('pinLocked', message, { minutes: numberAfter(details, 'PIN_MINUTES_') })
  if (details.includes('PIN_INVALID')) return new ApiFailure('pinInvalid', message, { left: numberAfter(details, 'PIN_LEFT_') })
  if (details.includes('ALREADY_QUEUED')) return new ApiFailure('alreadyQueued', message)
  // Posle PIN-a, jedino što servis još odbija sa 401 ili 403 jeste sam kiosk: nema ključa, ključ nije ispravan ili nema pravo.
  if (status === 401 || status === 403) return new ApiFailure('notConnected', message)
  if (status === 404 && call === 'checkIn') return new ApiFailure('unknownCard', message)
  if (status >= 500 || status === 0) return new ApiFailure('unavailable', message)
  return new ApiFailure('rejected', message, { reasons })
}

export interface KioskApi {
  info(): Promise<KioskInfo>
  checkIn(tagSerial: string): Promise<KioskShipment[]>
  confirm(shipmentId: number, tagSerial: string, pin: string | null): Promise<KioskConfirmation>
}

/** Koliko se čeka odgovor servisa. Vozač ne sme da ostane pred ekranom koji ništa ne javlja. */
const TIMEOUT_MS = 10_000

export function createApi(deviceKey: () => string | null, send: typeof fetch = (...args) => fetch(...args), timeoutMs = TIMEOUT_MS): KioskApi {
  async function call<T>(name: 'info' | 'checkIn' | 'confirm', method: 'GET' | 'POST', path: string, body?: unknown): Promise<T> {
    const key = deviceKey()
    const abort = new AbortController()
    const timer = setTimeout(() => abort.abort(), timeoutMs)
    let res: Response
    let text: string
    try {
      res = await send('/api' + path, {
        method,
        signal: abort.signal,
        headers: { 'Content-Type': 'application/json', 'X-Tms-Client': 'kiosk', 'Accept-Language': language(), ...(key ? { 'X-Api-Key': key } : {}) },
        // Sa ključem kiosk je samo kiosk: prijava operatera iz istog pregledača se ne šalje.
        credentials: key ? 'omit' : 'same-origin',
        cache: 'no-store',
        body: body === undefined ? undefined : JSON.stringify(body),
      })
      text = await res.text()
    } catch {
      throw new ApiFailure('unavailable', t('Servis se ne javlja.'))
    } finally {
      clearTimeout(timer)
    }
    let data: unknown = null
    try {
      data = text ? JSON.parse(text) : null
    } catch {
      data = null
    }
    if (!res.ok) throw toFailure(res.status, data as { error?: string; details?: string[] } | null, name)
    return data as T
  }
  return {
    info: () => call('info', 'GET', '/kiosk/info'),
    checkIn: (tagSerial) => call('checkIn', 'POST', '/kiosk/check-in', { tagSerial }),
    confirm: (shipmentId, tagSerial, pin) => call('confirm', 'POST', '/kiosk/confirm', { shipmentId, tagSerial, pin }),
  }
}
