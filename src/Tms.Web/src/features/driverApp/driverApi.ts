// Pozivi sa strane vozača. Token stiže u delu adrese iza znaka #, koji pregledač ne šalje serveru, a servisu ide u zaglavlju.
import { ApiError, type Method } from '../../api/client'
import { language, locale, t } from '../../i18n'

const KEY = 'tms-driver-token'
let memory = ''

/** Preuzima token iz adrese i odmah ga sklanja iz nje. Važi dok je kartica pregledača otvorena. */
export function takeToken(): string {
  const fresh = window.location.hash.slice(1)
  if (fresh) {
    memory = fresh
    try {
      window.sessionStorage.setItem(KEY, fresh)
    } catch {
      // pregledač ne dozvoljava čuvanje; token ostaje u memoriji strane
    }
    window.history.replaceState(null, '', window.location.pathname)
  }
  if (!memory) {
    try {
      memory = window.sessionStorage.getItem(KEY) ?? ''
    } catch {
      memory = ''
    }
  }
  return memory
}

async function send(method: Method, path: string, body: unknown, headers: Record<string, string>): Promise<Response> {
  const res = await fetch('/api' + path, {
    method,
    headers: { 'Content-Type': 'application/json', 'X-Tms-Client': 'web', 'Accept-Language': language(), ...headers },
    credentials: 'omit',
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (res.ok) return res
  const failure = (await res.json().catch(() => ({}))) as { error?: string; details?: string[] }
  throw new ApiError(failure.error || t('Greška {status}', { status: res.status }), res.status, failure.details ?? [])
}

export async function driverApi<T = unknown>(method: Method, path: string, body?: unknown): Promise<T> {
  const text = await (await send(method, '/driver' + path, body, { 'X-Driver-Token': takeToken() })).text()
  return (text ? JSON.parse(text) : null) as T
}
export const driverFile = async (id: number): Promise<Blob> => (await send('GET', `/driver/documents/${id}/file`, undefined, { 'X-Driver-Token': takeToken() })).blob()
export const checkDocument = async (code: string) => (await (await send('GET', '/document-check', undefined, { 'X-Document-Code': code })).json()) as { state: 'Valid' | 'Changed' | 'Withdrawn' | 'Unknown' }

/** Vreme po satu terminala (bez zone), pa ga telefon iz druge zone ne pomera. */
export const clock = (local: string) => new Date(local).toLocaleString(locale(), { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
