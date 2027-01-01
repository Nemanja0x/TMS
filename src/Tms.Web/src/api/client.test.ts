import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError, isMachineCode, setAuthHandlers } from './client'

const respond = (status: number, body?: unknown) => vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body === undefined ? null : typeof body === 'string' ? body : JSON.stringify(body), { status }))

const unauthorized = vi.fn()
const passwordChangeRequired = vi.fn()
beforeEach(() => {
  unauthorized.mockReset()
  passwordChangeRequired.mockReset()
  setAuthHandlers({ unauthorized, passwordChangeRequired })
})

describe('api', () => {
  it('šalje telo kao JSON, sa zaglavljem klijenta i kolačićem istog porekla', async () => {
    const fetchMock = respond(200, { id: 7 })
    await expect(api('POST', '/shipments', { type: 'TruckLoading' })).resolves.toEqual({ id: 7 })
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe('/api/shipments')
    expect(init).toMatchObject({ method: 'POST', credentials: 'same-origin', body: '{"type":"TruckLoading"}' })
    expect(init?.headers).toMatchObject({ 'X-Tms-Client': 'web', 'Accept-Language': 'sr', 'Content-Type': 'application/json' })
  })
  it('zahtev bez tela ne šalje telo', async () => {
    const fetchMock = respond(200, [])
    await api('GET', '/shipments')
    expect(fetchMock.mock.calls[0][1]?.body).toBeUndefined()
  })
  it('prazan odgovor (204) vraća null', async () => {
    respond(204)
    await expect(api('POST', '/auth/logout')).resolves.toBeNull()
  })
  it('grešku servisa prenosi sa porukom, statusom i detaljima', async () => {
    respond(409, { error: 'Zapis je u međuvremenu izmenjen.', details: ['version'] })
    const error = await api('PUT', '/tanks/1', {}).catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect(error).toMatchObject({ message: 'Zapis je u međuvremenu izmenjen.', status: 409, details: ['version'] })
  })
  it('odgovor koji nije JSON daje poruku sa brojem greške', async () => {
    respond(502, '<html>Bad gateway</html>')
    await expect(api('GET', '/system')).rejects.toMatchObject({ message: 'Greška 502', status: 502, details: [] })
  })
  it('na 401 javlja da sesije više nema', async () => {
    respond(401, { error: 'Prijava je potrebna.' })
    await expect(api('GET', '/shipments')).rejects.toBeInstanceOf(ApiError)
    expect(unauthorized).toHaveBeenCalledOnce()
  })
  it('pogrešna lozinka pri prijavi nije istek sesije', async () => {
    respond(401, { error: 'Pogrešno korisničko ime ili lozinka.' })
    await expect(api('POST', '/auth/login', {})).rejects.toMatchObject({ message: 'Pogrešno korisničko ime ili lozinka.' })
    expect(unauthorized).not.toHaveBeenCalled()
  })
  it('na 403 sa oznakom obavezne promene lozinke javlja to, a na obično 403 ne', async () => {
    respond(403, { error: 'Lozinka mora biti promenjena.', details: ['PASSWORD_CHANGE_REQUIRED'] })
    await expect(api('GET', '/shipments')).rejects.toBeInstanceOf(ApiError)
    expect(passwordChangeRequired).toHaveBeenCalledOnce()
    respond(403, { error: 'Nemate pravo na ovu radnju.' })
    await expect(api('DELETE', '/shipments/1')).rejects.toBeInstanceOf(ApiError)
    expect(passwordChangeRequired).toHaveBeenCalledOnce()
  })
  it('oznake za program se razlikuju od razloga za čoveka', () => {
    for (const code of ['OVERRIDE_REQUIRED', 'PASSWORD_CHANGE_REQUIRED', 'PIN_INVALID', 'PIN_LOCKED']) expect(isMachineCode(code)).toBe(true)
    for (const reason of ['Vozaču je istekao ADR.', 'ADR', 'T13', 'NI 123-AA', 'Vozilo je blokirano']) expect(isMachineCode(reason)).toBe(false)
  })
})
