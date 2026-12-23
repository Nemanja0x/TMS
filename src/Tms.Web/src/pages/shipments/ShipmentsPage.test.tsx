import { describe, expect, it, vi } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router'
import type { Lookups } from '../../api/types'
import { PromptHost } from '../../lib/PromptHost'
import { LookupsContext } from '../../lib/lookups'
import { ShipmentDetailRoute } from './ShipmentDetail'
import { ShipmentsPage } from './ShipmentsPage'

const lookups = {
  companies: [{ id: 3, name: 'Jug Petrol d.o.o.', types: 'Customer' }],
  materials: [],
  products: [{ id: 1, name: 'Evro dizel (ED)' }],
  persons: [],
  transportUnits: [],
  vehicles: [],
  consists: [],
  tanks: [],
  bays: [],
  arms: [],
} as unknown as Lookups

const segment = (number: number, compartmentNo: number, orderedQuantity: number, isControl = false) => ({ number, compartmentNo, orderedQuantity, loadedQuantity: 0, loadedMassKg: 0, productId: 1, materialId: null, partnerId: 3, exactQuantity: false, isControl, armId: null, tankId: null, status: 'Pending' })
// Komoru 2 dele dva kupca, pa nalog ima i kontrolni (zbirni) segment za tu komoru.
const shipment = { id: 1, number: 'U-000001', externalId: 'SAP-70001', type: 'TruckLoading', status: 'Created', posting: 'NotPosted', note: null, errorText: null, segments: [segment(1, 1, 8000), segment(2, 2, 5000), segment(3, 2, 3000), segment(4, 2, 8000, true)] }
const row = { shipment, registration: 'NI 123-AA', driver: 'Marko Petrović', carrier: 'Transport Morava d.o.o.' }
const detail = { ...row, transactions: [], documents: [], comparison: null, queue: null, erp: [], controlQuantityL: null, log: [] }

type Call = { method: string; path: string; body: unknown }
function serve(routes: Record<string, (call: Call) => unknown>) {
  const calls: Call[] = []
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const call: Call = { method: init?.method ?? 'GET', path: String(input).replace('/api', ''), body: init?.body ? JSON.parse(String(init.body)) : undefined }
    calls.push(call)
    const handler = routes[`${call.method} ${call.path}`]
    if (!handler) return new Response(JSON.stringify({ error: `Nema odgovora za ${call.method} ${call.path}` }), { status: 404 })
    return new Response(JSON.stringify(handler(call)), { status: 200 })
  })
  return calls
}

const open = (path: string) =>
  render(
    <MantineProvider>
      <Notifications />
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <LookupsContext.Provider value={lookups}>
          <MemoryRouter initialEntries={[path]}>
            <Routes>
              <Route path="nalozi" element={<ShipmentsPage />}>
                <Route path=":id" element={<ShipmentDetailRoute />} />
              </Route>
            </Routes>
          </MemoryRouter>
          <PromptHost />
        </LookupsContext.Provider>
      </QueryClientProvider>
    </MantineProvider>,
  )

describe('ekran Nalozi', () => {
  it('lista: količine naloga ne računaju kontrolni segment dvaput', async () => {
    serve({ 'GET /shipments?type=TruckLoading': () => [row] })
    open('/nalozi')
    const line = (await screen.findByRole('link', { name: 'U-000001' })).closest('tr')!
    expect(within(line).getByText('16.000')).toBeInTheDocument()
    expect(within(line).getByText('Evro dizel (ED)')).toBeInTheDocument()
    expect(within(line).getByText('Kreirano')).toBeInTheDocument()
  })

  it('kartica menja vrstu naloga i čita listu te vrste', async () => {
    const calls = serve({ 'GET /shipments?type=TruckLoading': () => [row], 'GET /shipments?type=RailReceipt': () => [] })
    open('/nalozi')
    await screen.findByRole('link', { name: 'U-000001' })
    await userEvent.setup().click(screen.getByRole('tab', { name: 'Istovar vagon cisterni' }))
    expect(await screen.findByText('Nema podataka.')).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Istovar vagon cisterni' })).toHaveAttribute('aria-selected', 'true')
    expect(calls.map((c) => c.path)).toContain('/shipments?type=RailReceipt')
  })

  it('detalj: radnja se šalje servisu, a ekran se posle nje osvežava', async () => {
    let queued = false
    const calls = serve({
      'GET /shipments?type=TruckLoading': () => [row],
      'GET /shipments/1': () => (queued ? { ...detail, queue: { queueNumber: 7, status: 'Waiting', bayId: null } } : detail),
      'POST /shipments/1/enqueue': () => {
        queued = true
        return null
      },
    })
    open('/nalozi/1')
    const dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByText('4 (kontrolni)')).toBeInTheDocument()
    await userEvent.setup().click(within(dialog).getByRole('button', { name: 'Dodaj prioritetno' }))
    expect(await within(dialog).findByText(/red\. br\. 7/)).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'POST')).toMatchObject({ path: '/shipments/1/enqueue', body: { priority: true } })
    // Nalog je u redu, pa se više ne nudi ni dodavanje u red ni brisanje.
    expect(within(dialog).queryByRole('button', { name: 'Dodaj u red' })).not.toBeInTheDocument()
    expect(within(dialog).queryByRole('button', { name: 'Obriši' })).not.toBeInTheDocument()
  })

  it('detalj: odbijenu radnju prikazuje kao grešku i ne menja ekran', async () => {
    serve({ 'GET /shipments?type=TruckLoading': () => [row], 'GET /shipments/1': () => detail })
    open('/nalozi/1')
    const dialog = await screen.findByRole('dialog')
    await userEvent.setup().click(await within(dialog).findByRole('button', { name: 'Dodaj u red' }))
    expect(await screen.findByText('Nema odgovora za POST /shipments/1/enqueue')).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Dodaj u red' })).toBeInTheDocument()
  })
})
