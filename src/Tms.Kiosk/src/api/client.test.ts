import { describe, expect, it, vi } from 'vitest'
import { ApiFailure, createApi, toFailure } from './client'

const reply = (status: number, body?: unknown) => vi.fn(async () => new Response(body === undefined ? null : JSON.stringify(body), { status }))
const sent = (send: ReturnType<typeof reply>) => send.mock.calls[0] as unknown as [string, RequestInit & { headers: Record<string, string> }]

describe('pozivi servisa', () => {
  it('sa ključem uređaja kiosk se javlja samo ključem, bez prijave operatera iz pregledača', async () => {
    const send = reply(200, [])
    await createApi(() => 'kljuc-kioska', send).checkIn('TAG-1001')
    const [url, init] = sent(send)
    expect(url).toBe('/api/kiosk/check-in')
    expect(init.headers['X-Api-Key']).toBe('kljuc-kioska')
    expect(init.credentials).toBe('omit')
    expect(JSON.parse(init.body as string)).toEqual({ tagSerial: 'TAG-1001' })
  })

  it('bez ključa koristi prijavu operatera, uz zaglavlje koje servis traži za izmene', async () => {
    const send = reply(200, { queueNumber: 3, status: 'Waiting' })
    await createApi(() => null, send).confirm(7, 'TAG-1001', '1234')
    const [url, init] = sent(send)
    expect(url).toBe('/api/kiosk/confirm')
    expect(init.headers['X-Api-Key']).toBeUndefined()
    expect(init.headers['X-Tms-Client']).toBe('kiosk')
    expect(init.headers['Accept-Language']).toBe('sr')
    expect(init.credentials).toBe('same-origin')
    // Potvrda uvek nosi karticu: servis potvrđuje samo nalog vozila sa te kartice.
    expect(JSON.parse(init.body as string)).toEqual({ shipmentId: 7, tagSerial: 'TAG-1001', pin: '1234' })
  })

  it('servis koji se ne javlja i servis koji ne odgovori na vreme su ista stvar za vozača', async () => {
    const down = vi.fn(async () => {
      throw new TypeError('Failed to fetch')
    })
    await expect(createApi(() => null, down).info()).rejects.toMatchObject({ kind: 'unavailable' })
    vi.useFakeTimers()
    const silent = vi.fn((_: unknown, init?: RequestInit) => new Promise<Response>((_, reject) => init?.signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')))))
    const pending = createApi(() => null, silent as never, 10_000).info()
    const outcome = expect(pending).rejects.toMatchObject({ kind: 'unavailable' })
    await vi.advanceTimersByTimeAsync(10_000)
    await outcome
  })

  it('odgovor servisa koji nije JSON je greška servisa', async () => {
    const send = vi.fn(async () => new Response('<html>502</html>', { status: 502 }))
    await expect(createApi(() => null, send).info()).rejects.toMatchObject({ kind: 'unavailable' })
  })
})

describe('razlog odbijanja se čita iz statusa i oznaka, ne iz teksta poruke', () => {
  const kind = (status: number, details: string[] | undefined, call: 'info' | 'checkIn' | 'confirm') => toFailure(status, { error: 'x', details }, call)

  it('PIN', () => {
    expect(kind(403, ['PIN_INVALID', 'PIN_LEFT_3'], 'confirm')).toMatchObject({ kind: 'pinInvalid', left: 3 })
    expect(kind(403, ['PIN_INVALID'], 'confirm')).toMatchObject({ kind: 'pinInvalid', left: undefined })
    expect(kind(403, ['PIN_LOCKED', 'PIN_MINUTES_5'], 'confirm')).toMatchObject({ kind: 'pinLocked', minutes: 5 })
    expect(kind(429, ['PIN_LOCKED', 'PIN_MINUTES_2'], 'confirm')).toMatchObject({ kind: 'pinLocked', minutes: 2 })
  })

  it('kiosk koji servis ne poznaje', () => {
    expect(kind(401, [], 'info').kind).toBe('notConnected')
    expect(kind(403, [], 'checkIn').kind).toBe('notConnected')
    expect(kind(403, undefined, 'confirm').kind).toBe('notConnected')
    expect(kind(403, ['PASSWORD_CHANGE_REQUIRED'], 'info').kind).toBe('notConnected')
  })

  it('kartica i nalog', () => {
    expect(kind(404, [], 'checkIn').kind).toBe('unknownCard')
    expect(kind(409, ['ALREADY_QUEUED'], 'confirm').kind).toBe('alreadyQueued')
    // Razlozi za čoveka ostaju; oznake za program se ne prikazuju.
    const refused = kind(409, ['Vozaču je istekao ADR.', 'NEKA_OZNAKA'], 'confirm')
    expect(refused).toBeInstanceOf(ApiFailure)
    expect(refused).toMatchObject({ kind: 'rejected', reasons: ['Vozaču je istekao ADR.'] })
    expect(kind(404, ['NOT_ON_CARD'], 'confirm')).toMatchObject({ kind: 'rejected', reasons: [] })
  })

  it('greška servisa', () => {
    expect(kind(500, [], 'confirm').kind).toBe('unavailable')
    expect(toFailure(503, null, 'info').kind).toBe('unavailable')
  })
})
