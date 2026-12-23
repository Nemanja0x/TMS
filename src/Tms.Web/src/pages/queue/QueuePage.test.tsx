import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { QueuePage } from './QueuePage'

const bay = (id: number, name: string, kind = 'TruckLoading') => ({ id, version: 3, name, station: 'AC', kind, queueEnabled: true, maxVehicles: 1 })
const arm = (id: number, bayId: number, name: string) => ({ id, version: 5, name, bayId, productId: 1, materialId: null, active: true, recipeActive: true, controllerActive: true, tanks: [] })
const lookups = { bays: [bay(1, 'A1L'), bay(2, 'A2D'), bay(9, 'IST-1', 'TruckUnloading')], arms: [arm(11, 1, 'A1L-1'), arm(21, 2, 'A2D-1')], products: [{ id: 1, name: 'Evro dizel (ED)' }] }

const entry = (id: number, queueNumber: number, status: string, extra: object = {}) => ({
  entry: { id, version: 1, shipmentId: 100 + id, queueNumber, priority: 9, status, bayId: null, slotReleased: false, waitingReason: null, plan: [], ...extra },
  shipmentNumber: `U-00000${id}`,
  shipmentStatus: 'Created',
  registration: `NI 10${id}-AA`,
  bay: null,
  progress: 0,
  plan: [],
})
const settings = { id: 1, version: 4, running: true, priorityEnabled: false, nextCallSignal: 'ShipmentLoaded', thresholdPercent: 0, callTimeoutMinutes: 15, displayMessage: 'Dobro došli', lastQueueNumber: 3 }
// Dva vozila na ostrvima, tri čekaju; radnje nad redom se odnose samo na ona koja čekaju.
const queue = {
  settings,
  entries: [
    { ...entry(1, 1, 'Loading', { bayId: 1 }), bay: 'A1L', progress: 40, plan: [{ compartmentNo: 1, segmentNumber: 1, sequence: 1, arm: 'A1L-1', armId: 11 }] },
    { ...entry(2, 2, 'Called', { bayId: 2, priority: 0 }), bay: 'A2D' },
    entry(3, 3, 'Waiting', { waitingReason: 'nema slobodnog ostrva' }),
    entry(4, 4, 'Waiting'),
    entry(5, 5, 'Waiting'),
  ],
}

function open(extra: Record<string, (call: Call) => unknown> = {}) {
  const calls = serve({ 'GET /queue': () => queue, ...extra })
  openScreen(<Route path="red" element={<QueuePage />} />, { path: '/red', lookups })
  return calls
}
const rowOf = async (registration: string) => (await screen.findByRole('link', { name: registration })).closest('tr')!
const sent = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')

describe('ekran Red čekanja', () => {
  it('prikazuje prioritet, plan ruku ili razlog čekanja, i napredak', async () => {
    open()
    const loading = await rowOf('NI 101-AA')
    expect(within(loading).getByText('K1→A1L-1')).toBeInTheDocument()
    expect(within(loading).getByText('40%')).toBeInTheDocument()
    expect(within(await rowOf('NI 102-AA')).getByText('operater')).toBeInTheDocument()
    expect(within(await rowOf('NI 103-AA')).getByText('nema slobodnog ostrva')).toBeInTheDocument()
  })

  it('pomeranje računa mesto među vozilima koja čekaju, ne među svim u redu', async () => {
    const calls = open({ 'POST /queue/4/move': () => null })
    const user = userEvent.setup()
    await user.click(within(await rowOf('NI 104-AA')).getByRole('button', { name: 'Pomeri NI 104-AA napred' }))
    await user.click(within(await rowOf('NI 104-AA')).getByRole('button', { name: 'Pomeri NI 104-AA nazad' }))
    expect(sent(calls).map((c) => c.body)).toEqual([{ position: 0 }, { position: 2 }])
  })

  it('radnje zavise od statusa vozila', async () => {
    open()
    const loading = within(await rowOf('NI 101-AA'))
    // Vozilo koje se toči se ne uklanja iz reda i ne pomera; ostrvo mu se može osloboditi.
    expect(loading.getByRole('button', { name: 'Oslobodi ostrvo' })).toBeInTheDocument()
    expect(loading.queryByRole('button', { name: 'Ukloni' })).not.toBeInTheDocument()
    expect(loading.queryByRole('button', { name: /Pomeri/ })).not.toBeInTheDocument()
    const waiting = within(await rowOf('NI 103-AA'))
    expect(waiting.queryByRole('button', { name: 'Oslobodi ostrvo' })).not.toBeInTheDocument()
    expect(waiting.getByRole('button', { name: 'Ukloni' })).toBeInTheDocument()
    // Ostrvo se dodeljuje samo među utovarnim ostrvima za autocisterne.
    expect(within(waiting.getByRole('combobox')).getAllByRole('option').map((o) => o.textContent)).toEqual(['Dodeli ostrvo…', 'A1L', 'A2D'])
  })

  it('dodela ostrva i uklanjanje sa razlogom', async () => {
    const calls = open({ 'POST /queue/3/assign': () => ({}), 'DELETE /queue/5?reason=kvar%20vozila': () => null })
    const user = userEvent.setup()
    await user.selectOptions(within(await rowOf('NI 103-AA')).getByRole('combobox'), 'A2D')
    expect(await screen.findByText('Ostrvo dodeljeno.')).toBeInTheDocument()
    await user.click(within(await rowOf('NI 105-AA')).getByRole('button', { name: 'Ukloni' }))
    const reason = await screen.findByRole('textbox', { name: 'Razlog uklanjanja iz reda:' })
    expect(reason).toHaveValue('vozač odustao')
    await user.clear(reason)
    await user.type(reason, 'kvar vozila{Enter}')
    expect(await screen.findByText('Uklonjeno iz reda.')).toBeInTheDocument()
    expect(sent(calls).map((c) => `${c.method} ${c.path}`)).toEqual(['POST /queue/3/assign', 'DELETE /queue/5?reason=kvar%20vozila'])
    expect(sent(calls)[0].body).toEqual({ bayId: 2 })
  })

  it('odustajanje od razloga ne uklanja vozilo', async () => {
    const calls = open()
    const user = userEvent.setup()
    await user.click(within(await rowOf('NI 105-AA')).getByRole('button', { name: 'Ukloni' }))
    await user.click(await screen.findByRole('button', { name: 'Otkaži' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(sent(calls)).toEqual([])
  })

  it('podešavanja se čuvaju sa verzijom zapisa', async () => {
    const calls = open({ 'PUT /queue/settings': (call) => call.body })
    const user = userEvent.setup()
    const message = await screen.findByLabelText('Poruka vozačima na displeju')
    await user.clear(message)
    await user.type(message, 'Pauza do 14h')
    await user.click(screen.getByLabelText('Prioritet kompanija uključen'))
    await user.click(screen.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Podešavanja sačuvana.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ ...settings, displayMessage: 'Pauza do 14h', priorityEnabled: true })
  })

  it('ostrvo i ruka se čuvaju celim zapisom, pa se šifarnici čitaju ponovo', async () => {
    const calls = open({ 'PUT /bays/2': (call) => call.body, 'PUT /arms/11': (call) => call.body })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('checkbox', { name: 'Ostrvo A2D u automatskom redu' }))
    await user.click(screen.getByRole('checkbox', { name: /A1L-1 · Evro dizel/ }))
    await waitFor(() => expect(sent(calls)).toHaveLength(2))
    expect(sent(calls)[0]).toMatchObject({ path: '/bays/2', body: { ...bay(2, 'A2D'), queueEnabled: false } })
    expect(sent(calls)[1]).toMatchObject({ path: '/arms/11', body: { ...arm(11, 1, 'A1L-1'), active: false, recipeActive: false } })
  })
})
