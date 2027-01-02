import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { publicPage } from './PublicPages'
import type { Trip } from './types'

const trip: Trip = {
  terminal: 'Terminal Primer', number: 'U-000001', type: 'TruckLoading', status: 'Created', vehicle: 'NI 123-AA', carrier: 'Prevoz', driver: 'Marko', pinRequired: true, linkUntil: '2026-03-11T10:00', appointment: { from: '2026-03-10T10:00', to: '2026-03-10T11:00', status: 'Booked' },
  permits: [{ type: 'ADR', name: 'Marko', state: 'DueSoon', validUntil: '2026-03-20', blocking: true }], problems: [], queue: { number: 7, status: 'Waiting', ahead: 2, waitMinutes: 35, bay: null, reason: null }, canCheckIn: false,
  cargo: [{ compartment: 1, product: 'Dizel', quantityL15: 8000, loadedL15: 0, status: 'Pending', customer: 'Kupac', address: 'Glavna 1' }], safety: { version: 3, text: 'Nosite opremu.', confirmedAt: null }, check: { name: 'Pregled', items: [{ no: 1, text: 'Ventili zatvoreni', answer: 'Open', note: null }] }, checkAvailable: true, checkRequired: true, documents: [], duty: null,
}
const show = () => openScreen(<Route path="*" element={publicPage('/vozilo')} />, { path: '/vozilo' })
beforeEach(() => window.history.replaceState(null, '', '/vozilo#tajni-token'))
afterEach(() => { vi.restoreAllMocks(); window.sessionStorage.clear() })

it('adrese van strana za vozača ostaju aplikaciji', () => {
  expect(publicPage('/')).toBeNull()
  expect(publicPage('/vozac')).toBeNull()
  expect(publicPage('/provera')).not.toBeNull()
})

it('token ide u zaglavlju, nestaje iz adrese i nije u putanji poziva', async () => {
  const calls = serve({ 'GET /driver/trip': () => trip })
  show()
  expect(await screen.findByText('Vaš broj u redu: 7')).toBeInTheDocument()
  expect(window.location.hash).toBe('')
  expect(calls.every((c) => !c.path.includes('tajni-token'))).toBe(true)
  expect((vi.mocked(fetch).mock.calls[0][1]!.headers as Record<string, string>)['X-Driver-Token']).toBe('tajni-token')
  expect(screen.getByText(/Procena čekanja: oko 35 min/)).toBeInTheDocument()
  expect(screen.getByText('uskoro ističe')).toBeInTheDocument()
})

it('potvrda obaveštenja i pregled šalju PIN, a odgovor „ne“ traži razlog', async () => {
  const calls = serve({ 'GET /driver/trip': () => trip, 'POST /driver/safety': () => null, 'POST /driver/truck-check/1': () => null })
  show()
  await userEvent.type(await screen.findByLabelText('PIN'), '1234')
  await userEvent.click(screen.getByRole('button', { name: 'Pročitao sam i razumem' }))
  await waitFor(() => expect(calls.find((c) => c.path === '/driver/safety')?.body).toEqual({ pin: '1234', version: 3 }))
  await userEvent.click(screen.getByRole('button', { name: 'Ne' }))
  await userEvent.type(screen.getByLabelText('Šta nije u redu?'), 'Curi')
  await userEvent.click(screen.getByRole('button', { name: 'Sačuvaj' }))
  await waitFor(() => expect(calls.find((c) => c.path === '/driver/truck-check/1')?.body).toEqual({ pin: '1234', answer: 'No', note: 'Curi' }))
})

it('pozvan vozač prvo vidi ostrvo, a dokument potpisuje posle čitanja', async () => {
  const calls = serve({
    'GET /driver/trip': () => ({ ...trip, status: 'Loaded', queue: { ...trip.queue, status: 'Loaded', bay: 'A1L' }, documents: [{ id: 5, title: 'Otpremnica 1', canSign: true, signedAt: null }] }),
    'GET /driver/documents/5': () => ({ id: 5, title: 'Otpremnica 1', html: '<p>Sadržaj</p>', contentHash: 'abc' }), 'POST /driver/documents/5/sign': () => null,
  })
  show()
  expect(await screen.findByText('A1L')).toBeInTheDocument()
  await userEvent.click(screen.getByRole('button', { name: 'Pročitaj i potpiši' }))
  expect((await screen.findByTitle('Otpremnica 1')).getAttribute('sandbox')).toBe('')
  const pad = screen.getByLabelText('Polje za potpis')
  expect(screen.getByRole('button', { name: 'Potpiši' })).toBeDisabled()
  fireEvent.pointerDown(pad, { clientX: 10, clientY: 10 })
  fireEvent.pointerMove(pad, { clientX: 60, clientY: 40 })
  fireEvent.pointerUp(pad)
  await userEvent.click(screen.getByRole('button', { name: 'Potpiši' }))
  await waitFor(() => expect(calls.find((c) => c.path === '/driver/documents/5/sign')?.body).toMatchObject({ contentHash: 'abc' }))
  expect((calls.find((c) => c.path === '/driver/documents/5/sign')!.body as { strokes: number[][] }).strokes[0]).toHaveLength(4)
})

it('nevažeća veza pokazuje samo poruku', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify({ error: 'Veza nije važeća.' }), { status: 401 }))
  show()
  expect(await screen.findByText('Veza nije važeća.')).toBeInTheDocument()
  expect(screen.queryByLabelText('PIN')).toBeNull()
})

it('provera dokumenta kaže samo stanje i da to nije kvalifikovani potpis', async () => {
  window.history.replaceState(null, '', '/provera#KOD')
  serve({ 'GET /document-check': () => ({ state: 'Changed' }) })
  openScreen(<Route path="*" element={publicPage('/provera')} />, { path: '/provera' })
  expect(await screen.findByText('Dokument je izdat, ali je zapis posle toga promenjen.')).toBeInTheDocument()
  expect(screen.getByText('Ovo nije kvalifikovani elektronski potpis ni pečat.')).toBeInTheDocument()
  expect((vi.mocked(fetch).mock.calls[0][1]!.headers as Record<string, string>)['X-Document-Code']).toBe('KOD')
})
