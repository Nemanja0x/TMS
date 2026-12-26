// Jedini ulaz ka /api. Prijava je kolačić istog porekla; izmene nose zaglavlje X-Tms-Client, bez kog ih servis odbija.

export class ApiError extends Error {
  readonly status: number
  readonly details: string[]
  constructor(message: string, status: number, details: string[]) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.details = details
  }
}

/** Oznake u `details` koje su namenjene programu, ne čoveku. */
export const OVERRIDE_REQUIRED = 'OVERRIDE_REQUIRED'
export const PASSWORD_CHANGE_REQUIRED = 'PASSWORD_CHANGE_REQUIRED'
/** Servis oznake za program piše velikim slovima sa donjom crtom (PIN_INVALID, OVERRIDE_REQUIRED); razlozi za čoveka su rečenice. */
export const isMachineCode = (detail: string) => /^[A-Z][A-Z0-9]*(_[A-Z0-9]+)+$/.test(detail)

type AuthHandlers = {
  /** Sesija je istekla ili je nema: nazad na prijavu. */
  unauthorized: () => void
  /** Lozinka je istekla ili ju je administrator promenio dok je korisnik radio. */
  passwordChangeRequired: () => void
}
let handlers: AuthHandlers = { unauthorized: () => {}, passwordChangeRequired: () => {} }
export function setAuthHandlers(next: AuthHandlers) {
  handlers = next
}

export type Method = 'GET' | 'POST' | 'PUT' | 'DELETE'

export async function api<T = unknown>(method: Method, path: string, body?: unknown): Promise<T> {
  const res = await fetch('/api' + path, {
    method,
    headers: { 'Content-Type': 'application/json', 'X-Tms-Client': 'web' },
    credentials: 'same-origin',
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await res.text()
  let data: unknown = null
  try {
    data = text ? JSON.parse(text) : null
  } catch {
    data = { error: `Greška ${res.status}` }
  }
  if (!res.ok) {
    const failure = (data ?? {}) as { error?: string; details?: string[] }
    const details = failure.details ?? []
    if (res.status === 401 && !path.startsWith('/auth/login')) handlers.unauthorized()
    if (res.status === 403 && details.includes(PASSWORD_CHANGE_REQUIRED)) handlers.passwordChangeRequired()
    throw new ApiError(failure.error || `Greška ${res.status}`, res.status, details)
  }
  return data as T
}
