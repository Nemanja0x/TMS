import { Route } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { openScreen, serve } from '../../test/host'
import { DeliveryNotePage } from './DeliveryNotePage'
import { DeliveryNotesPage } from './DeliveryNotesPage'
import { Hazards } from './Hazards'
import { deep, flat } from './words'

const party = (name: string) => ({ name, taxId: '900000001', registrationNumber: '90000001', publicSectorId: null, street: 'Ulica 1', city: 'Primer', postalCode: null, country: 'RS', phone: null, email: null })
const place = { street: 'Ulica 1', city: 'Primer', postalCode: null, country: 'RS', note: null }
const line = (number: number, name: string) => ({ number, productId: 1, materialId: null, name, code: 'D', quantity: 10000, massKg: 8350, density15: 835, excise: true, hazard: null, received: null, rejected: null, remark: null })
const note = (more: object) => ({ id: 7, version: 1, number: 'EO-7', direction: 'Dispatch', mode: 'Truck', shipmentId: 3, partnerId: 2, status: 'Draft', sender: party('Terminal T'), receiver: party('Kupac K'), carrier: null, from: place, to: place, transport: 'Carrier', vehicle: 'PR 1', driverFirstName: 'Petar', driverLastName: 'P', orderReference: null, remark: null, lines: [line(1, 'Dizel')], createdUtc: '2026-03-10T08:00:00Z', plannedStartUtc: null, plannedEndUtc: null, sentUtc: null, startedUtc: null, officialId: null, simulated: true, paperNumber: null, errorCode: null, errorText: null, viewAttachmentId: null, history: [], hazardText: null, ...more })
const view = (more: object, rest: object) => ({ note: note(more), shipment: 'U-3', gaps: [], deadline: null, late: false, explanation: null, waiting: null, measured: [], actions: [], remarks: [], ...rest })
const settings = { id: 1, version: 2, enabled: true, autoSend: false, exitWaits: false, confirmWorkingDays: 3, receiptDays: 8, answerDays: 30, paperWorkingDays: 1, validityDays: 30, warnDays: 1, startMinutes: 15, travelHours: 4 }
const state = { simulated: true, problem: null, readError: null, readUtc: null, settings }
const may = ['compliance.manage', 'assistant.use']
const detail = <Route path="/e-otpremnice/:id" element={<DeliveryNotePage />} />

afterEach(() => { cleanup(); vi.restoreAllMocks() })

describe('otpremnice', () => {
  it('spisak pokazuje simulaciju, šta nedostaje i rok koji je prošao', async () => {
    const row = { id: 7, number: 'EO-7', direction: 'Dispatch', mode: 'Truck', status: 'Draft', partner: 'Kupac K', goods: 'Dizel', quantity: 10000, vehicle: 'PR 1', shipmentId: 3, shipment: 'U-3', createdUtc: '2026-03-10T08:00:00Z', officialId: null, simulated: true, missing: 2, dueOn: null, due: null, late: false, waiting: false, problem: false }
    serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes?direction=Dispatch&open=true': () => [row, { ...row, id: 8, number: 'EO-8', status: 'Paper', missing: 0, due: 'Papirnu uneti u portal', dueOn: '2026-03-09', late: true }] })
    openScreen(<Route path="/e-otpremnice" element={<DeliveryNotesPage />} />, { path: '/e-otpremnice' })
    expect(await screen.findByText('EO-7')).toBeTruthy()
    expect(screen.getByText(/SIMULACIJA/)).toBeTruthy()
    expect(screen.getByText('Dopuniti podatke: 2')).toBeTruthy()
    expect(screen.getByText(/rok je prošao/)).toBeTruthy()
    expect(screen.queryByText('Napravi iz naloga')).toBeNull()
  })

  it('nepotpuna otpremnica kaže šta nedostaje i vodi na podatke firmi', async () => {
    serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({}, { gaps: [{ field: 'receiver', text: 'Primalac: PIB mora imati 9 cifara.' }], actions: ['edit', 'send', 'cancel'] }) })
    openScreen(detail, { path: '/e-otpremnice/7', permissions: may })
    expect(await screen.findByText(/Primalac: PIB mora/)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Podaci firmi' }).getAttribute('href')).toBe('/e-otpremnice?deo=firme')
    fireEvent.click(screen.getByRole('button', { name: 'Izmeni' }))
    expect(await screen.findByLabelText('Isporuka: ulica i broj *')).toBeTruthy()
  })

  it('izmena šalje sve delove zapisa i šifru po stavci', async () => {
    const calls = serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({}, { actions: ['edit'] }), 'PUT /delivery-notes/7': () => ({}) })
    openScreen(detail, { path: '/e-otpremnice/7', permissions: may })
    fireEvent.click(await screen.findByRole('button', { name: 'Izmeni' }))
    fireEvent.change(await screen.findByLabelText('Isporuka: mesto *'), { target: { value: 'Novi Primer' } })
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true))
    expect(calls.find((c) => c.method === 'PUT')!.body).toMatchObject({ version: 1, to: { city: 'Novi Primer', country: 'RS' }, from: { city: 'Primer' }, lines: [{ number: 1, code: 'D', density15: 835 }] })
  })

  it('greška: objašnjenje po pravilima, poruka portala i ponovno slanje', async () => {
    const calls = serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({ status: 'Error', errorCode: 'X-1' }, { explanation: { why: 'Primalac nije aktivan.', advice: 'Pozovite primaoca.' }, actions: ['edit', 'send', 'paper', 'cancel'] }), 'POST /delivery-notes/7/send': () => ({}) })
    openScreen(detail, { path: '/e-otpremnice/7', permissions: may })
    expect(await screen.findByText('Primalac nije aktivan.')).toBeTruthy()
    expect(screen.getByText('Poruka portala: X-1')).toBeTruthy()
    expect(screen.getByText(/bez AI modela/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Pošalji ponovo' }))
    fireEvent.click(await within(await screen.findByRole('dialog')).findByRole('button', { name: 'Pošalji' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ manual: false }))
  })

  it('prijemnica nudi izmereno, a šalje količine po stavci', async () => {
    const calls = serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({ direction: 'Receipt', status: 'Received', lines: [line(1, 'Dizel'), line(2, 'Benzin')] }, { measured: [{ line: 1, quantityL15: 9950 }], actions: ['receipt'] }), 'POST /delivery-notes/7/receipt': () => ({}) })
    openScreen(detail, { path: '/e-otpremnice/7', permissions: may })
    fireEvent.click(await screen.findByRole('button', { name: 'Prijemnica' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Pošalji prijemnicu' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ lines: [{ number: 1, received: 9950 }, { number: 2, received: 10000 }] }))
  })

  it('opasna roba: otpremnica kaže šta je upisano, a šta nije rečeno', async () => {
    const hazard = { hazardous: true, unNumber: '1202', shippingName: 'PRIMER', hazardClass: '3', packingGroup: '-', tunnelCode: 'D/E', hazardNumber: null, confirmed: true }
    serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({ lines: [{ ...line(1, 'Dizel'), hazard }, line(2, 'Benzin')] }, { gaps: [{ field: 'hazard', text: 'Stavka 1: nedostaje.' }] }) })
    openScreen(detail, { path: '/e-otpremnice/7' })
    expect(await screen.findByText('UN 1202, PRIMER, klasa 3, tunel D/E')).toBeTruthy()
    expect(screen.getByText('nije rečeno').closest('a')!.getAttribute('href')).toBe('/e-otpremnice?deo=opasna')
    expect(screen.getByRole('link', { name: 'Opasna roba' })).toBeTruthy()
  })

  it('opasna roba: ništa nije unapred tvrđeno, a čuva se ono što čovek upiše i potvrdi', async () => {
    const empty = { hazardous: null, unNumber: null, shippingName: null, hazardClass: null, packingGroup: null, tunnelCode: null, hazardNumber: null, confirmed: false }
    const item = { id: 0, version: 0, productId: 4, materialId: null, data: empty, source: null, example: false, confirmedBy: null, confirmedUtc: null }
    const calls = serve({ 'GET /delivery-notes/hazards': () => [{ hazard: item, name: 'Dizel', code: 'D', used: true }], 'PUT /delivery-notes/hazards': () => ({}) })
    openScreen(<Route path="/x" element={<Hazards />} />, { path: '/x', permissions: may })
    fireEvent.click(await screen.findByRole('button', { name: 'Upiši' }))
    const dialog = within(await screen.findByRole('dialog'))
    expect((dialog.getByLabelText('UN broj') as HTMLInputElement).value).toBe('')
    fireEvent.change(dialog.getByLabelText('Da li je roba opasna za prevoz'), { target: { value: 'yes' } })
    fireEvent.change(dialog.getByLabelText('UN broj'), { target: { value: '1202' } })
    fireEvent.click(dialog.getByLabelText('Proverio sam i potvrđujem podatke'))
    fireEvent.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ productId: 4, data: { hazardous: true, unNumber: '1202', confirmed: true } }))
  })

  it('bez prava nema radnji', async () => {
    serve({ 'GET /delivery-notes/state': () => state, 'GET /delivery-notes/7': () => view({}, { actions: ['edit', 'send', 'cancel', 'trial'] }) })
    openScreen(detail, { path: '/e-otpremnice/7' })
    expect(await screen.findByText('Otpremnica EO-7')).toBeTruthy()
    for (const name of ['Pošalji', 'Izmeni', 'Storniraj', 'Odbij sve']) expect(screen.queryByRole('button', { name })).toBeNull()
  })

  it('unutrašnji delovi zapisa prežive put kroz formu', () => {
    const source = { id: 1, from: { city: 'A', note: null }, to: { city: 'B' } }
    expect(deep(flat(source, ['from', 'to']))).toEqual(source)
  })
})
