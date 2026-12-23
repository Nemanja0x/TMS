import { describe, expect, it } from 'vitest'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { OverviewPage } from './OverviewPage'

const bay = (id: number, name: string, kind: string) => ({ id, version: 1, name, station: 'AC', kind, queueEnabled: true, maxVehicles: 1 })
const arm = (id: number, bayId: number, name: string, extra: object = {}) => ({ id, version: 1, name, bayId, productId: 1, materialId: null, active: true, recipeActive: true, controllerActive: true, tanks: [], ...extra })
const lookups = { bays: [bay(1, 'A1L', 'TruckLoading'), bay(2, 'A2D', 'TruckLoading'), bay(9, 'IST-1', 'TruckUnloading')], products: [{ id: 1, name: 'Evro dizel (ED)' }], materials: [] }
const entry = (id: number, status: string, bayId: number | null, waitingReason: string | null = null) => ({
  entry: { id, shipmentId: 100 + id, queueNumber: id, priority: 9, status, bayId, slotReleased: false, waitingReason, plan: [] },
  shipmentNumber: `U-00000${id}`,
  registration: `NI 10${id}-AA`,
  bay: null,
  progress: 0,
  plan: [],
})
const arms = [
  { arm: arm(11, 1, 'A1L-1'), live: { armId: 11, reference: 'T-1', presetQuantity: 8000, loadedQuantity: 2000, running: true }, authorization: null },
  { arm: arm(12, 1, 'A1L-2', { recipeActive: false }), live: null, authorization: null },
  { arm: arm(21, 2, 'A2D-1'), live: null, authorization: null },
  { arm: arm(91, 9, 'IST-1', { productId: null }), live: null, authorization: null },
]
const queue = { settings: {}, entries: [entry(1, 'Loading', 1), entry(2, 'Waiting', 2, 'ostrvo zauzeto'), entry(3, 'Waiting', null)] }
const sim = { settings: {}, events: [], erpMessages: [], runs: [], lights: [{ bayId: 1, bay: 'A1L', entry: 'Red', exit: 'Green' }, { bayId: 2, bay: 'A2D', entry: 'Green', exit: 'Red' }, { bayId: 9, bay: 'IST-1', entry: 'Red', exit: 'Red' }] }

const card = async (name: string) => (await screen.findByRole('heading', { name: new RegExp(`^${name}`) })).closest('.card') as HTMLElement

describe('ekran Pregled pretakališta', () => {
  it('ostrvo prikazuje vozilo, stanje ruku i točenje u toku', async () => {
    serve({ 'GET /loading/arms': () => arms, 'GET /queue': () => queue, 'GET /sim': () => sim })
    openScreen(<Route path="pregled" element={<OverviewPage />} />, { path: '/pregled', lookups })
    const a1 = within(await card('A1L'))
    expect(a1.getByText('NI 101-AA')).toBeInTheDocument()
    expect(a1.getByText('Utovar u toku')).toBeInTheDocument()
    expect(a1.getByText('2.000 / 8.000 L')).toBeInTheDocument()
    expect(a1.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '25')
    expect(a1.getByText('isključena')).toBeInTheDocument()
    // Vozilo koje čeka nije na ostrvu, čak i kada mu je ostrvo već određeno.
    const a2 = within(await card('A2D'))
    expect(a2.getByText('Slobodno')).toBeInTheDocument()
    expect(a2.getByText('spremna')).toBeInTheDocument()
    const unloading = within(await card('IST-1'))
    expect(unloading.getByText('Istovarno mesto')).toBeInTheDocument()
    expect(unloading.getByText('sva roba')).toBeInTheDocument()
    // Semafore imaju samo utovarna ostrva za autocisterne.
    expect(a1.getByText('ulaz')).toBeInTheDocument()
    expect(unloading.queryByText('ulaz')).not.toBeInTheDocument()
  })

  it('čekaju na poziv: samo vozila sa statusom Čeka', async () => {
    serve({ 'GET /loading/arms': () => arms, 'GET /queue': () => queue, 'GET /sim': () => sim })
    openScreen(<Route path="pregled" element={<OverviewPage />} />, { path: '/pregled', lookups })
    const waiting = within((await screen.findByRole('heading', { name: 'Čekaju na poziv (2)' })).closest('.card') as HTMLElement)
    expect(waiting.getAllByRole('row')).toHaveLength(3)
    expect(waiting.getByText('ostrvo zauzeto')).toBeInTheDocument()
    expect(waiting.queryByText('NI 101-AA')).not.toBeInTheDocument()
  })

  it('prekid točenja se šalje za tu ruku', async () => {
    const calls = serve({ 'GET /loading/arms': () => arms, 'GET /queue': () => queue, 'GET /sim': () => sim, 'POST /loading/abort': () => null })
    openScreen(<Route path="pregled" element={<OverviewPage />} />, { path: '/pregled', lookups })
    await userEvent.setup().click(within(await card('A1L')).getByRole('button', { name: 'Prekini' }))
    expect(await screen.findByText('Poslat prekid.')).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'POST')).toMatchObject({ path: '/loading/abort', body: { armId: 11, reason: 'operater' } })
  })

  it('mešovito, sa pravim uređajima na terenu: semafori iz simulatora se ne prikazuju', async () => {
    const calls = serve({ 'GET /loading/arms': () => arms, 'GET /queue': () => queue, 'GET /sim': () => sim })
    openScreen(<Route path="pregled" element={<OverviewPage />} />, { path: '/pregled', lookups, simulation: true, fieldDevices: 'Production' })
    expect(within(await card('A1L')).queryByText('ulaz')).not.toBeInTheDocument()
    expect(calls.map((c) => c.path)).not.toContain('/sim')
  })

  it('u produkciji nema simulatora, pa ni semafora ni poziva ka njemu', async () => {
    const calls = serve({ 'GET /loading/arms': () => arms, 'GET /queue': () => queue })
    openScreen(<Route path="pregled" element={<OverviewPage />} />, { path: '/pregled', lookups, simulation: false })
    expect(within(await card('A1L')).queryByText('ulaz')).not.toBeInTheDocument()
    expect(calls.map((c) => c.path)).not.toContain('/sim')
  })
})
