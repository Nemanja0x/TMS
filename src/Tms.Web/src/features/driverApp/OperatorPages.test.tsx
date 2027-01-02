import { afterEach, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { driverApp } from './index'
import type { Proposal, TripRow, Unattended } from './types'

const routes = driverApp.routes.map((r) => <Route key={r.path} path={r.path} element={r.element} />)
const row: TripRow = { shipmentId: 1, appointmentId: null, number: 'U-000001', type: 'TruckLoading', vehicle: 'NI 123-AA', carrier: 'Prevoz', driver: 'Marko', status: 'Created', startUtc: null, link: null, safetyConfirmed: false, check: 'None' }
afterEach(() => vi.restoreAllMocks())

it('veza se pravi na klik i pokazuje jednom, sa QR kodom', async () => {
  const calls = serve({ 'GET /terminal': () => ({}), 'GET /driver-app/trips': () => [row], 'POST /driver-app/links': () => ({ id: 1, url: 'https://t.example/vozilo#abc', expiresUtc: '2026-03-11T10:00:00Z', qrSize: 45, qrPath: 'M4 4h7v1h-7z' }) })
  openScreen(routes, { path: '/vozaci-na-putu', permissions: ['driver.links'] })
  await userEvent.click(await screen.findByRole('button', { name: 'Napravi vezu' }))
  expect(await screen.findByDisplayValue('https://t.example/vozilo#abc')).toBeInTheDocument()
  expect(screen.getByLabelText('QR kod')).toBeInTheDocument()
  expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ shipmentId: 1, appointmentId: null, hours: null })
})

it('bez prava nema dugmeta za vezu', async () => {
  serve({ 'GET /terminal': () => ({}), 'GET /driver-app/trips': () => [row] })
  openScreen(routes, { path: '/vozaci-na-putu' })
  await screen.findByText('NI 123-AA')
  expect(screen.queryByRole('button', { name: 'Napravi vezu' })).toBeNull()
})

const plan = { fills: [{ compartmentNo: 2, orderId: 9, productId: 1, quantityL15: 5000 }], findings: [{ kind: 'NotChecked' as const, text: 'Osovine nisu proverene.' }], axles: [], cargoKg: 4175, acceptable: true }
const proposal: Proposal = { shipmentId: 1, version: 4, number: 'U-000001', vehicle: 'NI 123-AA', editable: true, compartments: [{ number: 1, unit: 'NI 123-AA', capacityL: 8000, previous: 'Benzin', fromHistory: true }], current: { ...plan, acceptable: false }, proposal: plan, products: { 1: 'Dizel' }, orders: { 9: 'SO-1' } }

it('raspored: kaže šta nije provereno, a prihvatanje šalje verziju i predlog', async () => {
  const calls = serve({ 'GET /driver-app/trips': () => [row], 'POST /driver-app/compartments/1': () => proposal, 'POST /driver-app/compartments/1/accept': () => ({}) })
  openScreen(routes, { path: '/raspored-komora', permissions: ['shipments.edit'] })
  await userEvent.selectOptions(await screen.findByLabelText('Nalog'), '1')
  expect((await screen.findAllByText('nije provereno')).length).toBeGreaterThan(0)
  await userEvent.click(screen.getByRole('button', { name: 'Prihvati raspored' }))
  await waitFor(() => expect(calls.find((c) => c.path.endsWith('/accept'))?.body).toEqual({ version: 4, fills: plan.fills, declared: [] }))
})

const state: Unattended = {
  plans: [{ id: 3, version: 2, name: 'Noć', active: true, days: ['Monday'], startMinute: 1320, endMinute: 360, stopBeforeEndMinutes: 30, maxQuantityL15: 30000, dutyName: 'Dežurni', dutyPhone: '000', escalationName: null, escalationPhone: null, stoppedUtc: null, stopReason: null, crewUntilUtc: null }],
  current: { planId: 3, endUtc: '2026-03-10T05:00:00Z', stopUtc: '2026-03-10T04:30:00Z', stopping: false }, alerts: [{ id: 8, version: 1, shipmentId: 1, text: 'Vozilo čeka.', raisedUtc: '2026-03-10T01:00:00Z', escalatedUtc: null, takenUtc: null, takenBy: null }],
}
it('rad bez posade: obustava traži razlog, a upozorenje se preuzima', async () => {
  const calls = serve({ 'GET /terminal': () => ({}), 'GET /unattended': () => state, 'POST /unattended/plans/3/stop': () => ({}), 'POST /unattended/alerts/8/take': () => ({}) })
  openScreen(routes, { path: '/bez-posade', permissions: ['queue.manage'] })
  expect(await screen.findByText('Terminal sada radi bez posade')).toBeInTheDocument()
  expect(screen.getByText('22:00 – 06:00')).toBeInTheDocument()
  await userEvent.click(screen.getByRole('button', { name: 'Preuzimam' }))
  await waitFor(() => expect(calls.find((c) => c.path.endsWith('/take'))?.body).toEqual({ version: 1 }))
  await userEvent.click(screen.getByRole('button', { name: 'Obustavi' }))
  const dialog = await screen.findByRole('dialog')
  await userEvent.type(within(dialog).getByRole('textbox'), 'Vetar{Enter}')
  await waitFor(() => expect(calls.find((c) => c.path.endsWith('/stop'))?.body).toEqual({ version: 2, reason: 'Vetar' }))
  expect(screen.queryByRole('button', { name: 'Izmeni' })).toBeNull()
})
