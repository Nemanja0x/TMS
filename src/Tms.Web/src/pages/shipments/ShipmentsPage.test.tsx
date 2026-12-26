import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { ShipmentDetailRoute } from './ShipmentDetail'
import { ShipmentsPage } from './ShipmentsPage'

const lookups = { companies: [{ id: 3, name: 'Jug Petrol d.o.o.', types: 'Customer' }], products: [{ id: 1, name: 'Evro dizel (ED)' }] }

const segment = (number: number, compartmentNo: number, orderedQuantity: number, isControl = false) => ({ number, compartmentNo, orderedQuantity, loadedQuantity: 0, loadedMassKg: 0, productId: 1, materialId: null, partnerId: 3, exactQuantity: false, isControl, armId: null, tankId: null, status: 'Pending' })
// Komoru 2 dele dva kupca, pa nalog ima i kontrolni (zbirni) segment za tu komoru.
const shipment = { id: 1, number: 'U-000001', externalId: 'SAP-70001', type: 'TruckLoading', status: 'Created', posting: 'NotPosted', note: null, errorText: null, segments: [segment(1, 1, 8000), segment(2, 2, 5000), segment(3, 2, 3000), segment(4, 2, 8000, true)] }
const row = { shipment, registration: 'NI 123-AA', driver: 'Marko Petrović', carrier: 'Transport Morava d.o.o.' }
const detail = { ...row, transactions: [], documents: [], comparison: null, queue: null, erp: [], controlQuantityL: null, log: [] }

const open = (path: string) =>
  openScreen(
    <Route path="nalozi" element={<ShipmentsPage />}>
      <Route path=":id" element={<ShipmentDetailRoute />} />
    </Route>,
    { path, lookups },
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
    const dialog = await screen.findByRole('region', { name: 'Nalog U-000001' })
    expect(await within(dialog).findByText('4 (kontrolni)')).toBeInTheDocument()
    await userEvent.setup().click(within(dialog).getByRole('button', { name: 'Dodaj prioritetno' }))
    expect(await within(dialog).findByText(/red\. br\. 7/)).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'POST')).toMatchObject({ path: '/shipments/1/enqueue', body: { priority: true } })
    // Nalog je u redu, pa se više ne nudi ni dodavanje u red ni brisanje.
    expect(within(dialog).queryByRole('button', { name: 'Dodaj u red' })).not.toBeInTheDocument()
    expect(within(dialog).queryByRole('button', { name: 'Obriši' })).not.toBeInTheDocument()
  })

  it('otvoren nalog i lista se osvežavaju sami: status koji promeni točenje vidi se bez radnje na ekranu', async () => {
    let loaded = false
    const now = (status: string) => ({ ...detail.shipment, status })
    serve({
      'GET /shipments?type=TruckLoading': () => [{ ...row, shipment: loaded ? now('Loaded') : row.shipment }],
      'GET /shipments/1': () => ({ ...detail, shipment: loaded ? now('Loaded') : detail.shipment }),
    })
    open('/nalozi/1')
    const panel = await screen.findByRole('region', { name: 'Nalog U-000001' })
    expect(await within(panel).findByText('Kreirano')).toBeInTheDocument()
    loaded = true
    expect(await within(panel).findByText('Utovareno', {}, { timeout: 4000 })).toBeInTheDocument()
    const line = screen.getByRole('link', { name: 'U-000001' }).closest('tr') as HTMLElement
    expect(await within(line).findByText('Utovareno', {}, { timeout: 4000 })).toBeInTheDocument()
  })

  it('železnički nalog: red vagona prati pretakanje bez radnje na ekranu', async () => {
    let done = false
    const none = { measuredL15: null, measuredKg: null, diffL15: null, diffKg: null, percent: null, exceedsAllowed: null }
    const wagon = () => ({ segmentNumber: 1, sequence: 1, wagon: '33 72 7840 004-5', position: '2/1', orderedL15: 60000, declaredGrossKg: null, declaredTareKg: null, declaredNetKg: null, weighedGrossKg: null, weighedTareKg: 23680, weighedNetKg: null, weighedVolumeL15: null, meteredL15: done ? 60000 : 0, claim: 'None', claimComment: null, postMassKg: null, postVolumeL15: null, status: done ? 'Done' : 'Active' })
    const summary = () => ({ wagons: [wagon()], density15: 745, densitySource: 'proizvod', meteredTotalL15: done ? 60000 : 0, tankControlL: null, weighedNetTotalKg: null, weighedVolumeTotalL15: null, postMassTotalKg: null, postVolumeTotalL15: null, allWeighed: false, declaredTotalL15: 60000, declaredTotalKg: null, allowedL15: 90, allowedKg: null, meter: none, scale: none, tankDensityBefore: 745, tankDensityAfterComputed: null })
    const rail = { ...row, registration: 'Kompozicija 2', shipment: { ...shipment, id: 6, number: 'VU-000001', type: 'RailLoading', status: 'InProgress', segments: [{ ...segment(1, 1, 60000), status: 'Active' }] } }
    serve({ 'GET /shipments?type=TruckLoading': () => [], 'GET /shipments?type=RailLoading': () => [rail], 'GET /shipments/6': () => ({ ...detail, ...rail }), 'GET /rail/6/summary': summary })
    open('/nalozi/6')
    const panel = await screen.findByRole('region', { name: 'Nalog VU-000001' })
    const line = async () => within((await within(panel).findByText('33 72 7840 004-5')).closest('tr') as HTMLElement)
    expect((await line()).getByText('Toči se')).toBeInTheDocument()
    done = true
    // Obračun i vagoni se čitaju posebnim pozivom; i on se ponavlja dok je nalog otvoren.
    await waitFor(async () => expect((await line()).getByText('Gotovo')).toBeInTheDocument(), { timeout: 4000 })
  })

  it('detalj stoji pored liste: lista ostaje, izabrani red je označen, a zatvaranje vraća punu listu', async () => {
    serve({ 'GET /shipments?type=TruckLoading': () => [row], 'GET /shipments/1': () => ({ ...detail, log: [{ id: 5, atUtc: '2026-01-01T10:00:00Z', message: 'Nalog kreiran', operator: 'operater' }] }) })
    open('/nalozi/1')
    const panel = await screen.findByRole('region', { name: 'Nalog U-000001' })
    const line = screen.getByRole('link', { name: 'U-000001' })
    expect(line).toHaveAttribute('aria-current', 'true')
    expect(line.closest('tr')).toHaveClass('selected')
    // Uz otvoren nalog lista je sažeta; prevoznik se čita u nalogu.
    expect(screen.queryByRole('columnheader', { name: 'Prevoznik' })).not.toBeInTheDocument()
    const user = userEvent.setup()
    await user.click(await within(panel).findByRole('tab', { name: 'Dnevnik naloga' }))
    expect(await within(panel).findByText('Nalog kreiran')).toBeInTheDocument()
    // Nalog se može raširiti preko liste i vratiti pored nje.
    const expand = within(panel).getByRole('button', { name: 'Raširi nalog preko liste' })
    await user.click(expand)
    expect(expand).toHaveAttribute('aria-pressed', 'true')
    expect(panel.closest('.split')).toHaveClass('wide')
    await user.click(expand)
    expect(panel.closest('.split')).not.toHaveClass('wide')
    await user.click(within(panel).getByRole('button', { name: 'Zatvori nalog' }))
    expect(screen.queryByRole('region', { name: 'Nalog U-000001' })).not.toBeInTheDocument()
    expect(screen.getByRole('columnheader', { name: 'Prevoznik' })).toBeInTheDocument()
  })

  it('detalj: odbijenu radnju prikazuje kao grešku i ne menja ekran', async () => {
    serve({ 'GET /shipments?type=TruckLoading': () => [row], 'GET /shipments/1': () => detail })
    open('/nalozi/1')
    const dialog = await screen.findByRole('region', { name: 'Nalog U-000001' })
    await userEvent.setup().click(await within(dialog).findByRole('button', { name: 'Dodaj u red' }))
    expect(await screen.findByText('Nema odgovora za POST /shipments/1/enqueue')).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Dodaj u red' })).toBeInTheDocument()
  })
})
