import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { useQuery } from '@tanstack/react-query'
import { Route } from 'react-router'
import { api } from '../../api/client'
import { openScreen, serve, type Call } from '../../test/host'
import { MasterDataPage, OrdersPage } from './EntityView'

const lookups = {
  companies: [{ id: 1, name: 'Naftni terminal a.d.', types: 'Supplier, Internal' }, { id: 2, name: 'Jug Petrol', types: 'Customer' }, { id: 5, name: 'Transport Morava', types: 'Carrier' }],
  products: [{ id: 1, name: 'Evro dizel (ED)' }],
  materials: [{ id: 7, name: 'Dizel ED (bazni)' }],
}
const order = (id: number, extra: object = {}) => ({ id, version: 2, type: 'Sales', subType: 'Road', externalId: `SO-${id}`, partnerId: 2, productId: 1, materialId: null, quantity: 8000, uom: 'L15', unitPrice: null, contract: false, exactQuantity: false, internalProcurement: false, validTo: null, deliveryAddress: null, status: 'Created', processedQuantity: 0, ...extra })
const orders = [order(3, { status: 'Loaded', processedQuantity: 8000 }), order(2, { contract: true, exactQuantity: true }), order(1, { type: 'Purchase', productId: null, materialId: 7, partnerId: 1 })]

const sent = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')
const rowWith = async (text: string) => within((await screen.findByText(text)).closest('tr')!)
/** Stoji umesto okvira aplikacije, koji šifarnike čita jednom; po njemu se vidi da li su posle izmene pročitani ponovo. */
function LookupsReader() {
  useQuery({ queryKey: ['lookups'], queryFn: () => api('GET', '/lookups'), staleTime: Infinity })
  return null
}

describe('ekran Porudžbine', () => {
  const open = (extra: Record<string, (call: Call) => unknown> = {}) => {
    const calls = serve({ 'GET /orders': () => orders, 'GET /lookups': () => lookups, ...extra })
    openScreen(
      <Route
        path="porudzbine"
        element={
          <>
            <LookupsReader />
            <OrdersPage />
          </>
        }
      />,
      { path: '/porudzbine', lookups },
    )
    return calls
  }

  it('prikazuje vrstu, robu, ugovornu količinu i status', async () => {
    open()
    const contract = await rowWith('SO-2')
    expect(contract.getByText('ugovorna')).toBeInTheDocument()
    expect(contract.getByText('da')).toBeInTheDocument()
    const purchase = await rowWith('SO-1')
    expect(purchase.getByText('Porudžbenica')).toBeInTheDocument()
    expect(purchase.getByText('Dizel ED (bazni)')).toBeInTheDocument()
    // Učitana porudžbina se ne može ponovo označiti kao učitana.
    expect((await rowWith('SO-3')).queryByRole('button', { name: 'Učitana' })).not.toBeInTheDocument()
    expect((await rowWith('SO-2')).getByRole('button', { name: 'Učitana' })).toBeInTheDocument()
  })

  it('nova porudžbina kreće od početnih vrednosti; šifarnici se ne čitaju ponovo', async () => {
    const calls = open({ 'POST /orders': (call) => call.body })
    const user = userEvent.setup()
    await screen.findByText('SO-2')
    await user.click(screen.getByRole('button', { name: '+ Dodaj' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Novo – Porudžbine' }))
    expect(dialog.getByLabelText('Jedinica mere *')).toHaveValue('L15')
    await user.selectOptions(dialog.getByLabelText('Kupac / dobavljač *'), 'Jug Petrol')
    await user.selectOptions(dialog.getByLabelText('Proizvod (prodaja)'), 'Evro dizel (ED)')
    await user.clear(dialog.getByLabelText('Količina *'))
    await user.type(dialog.getByLabelText('Količina *'), '4000')
    await user.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0]).toMatchObject({ method: 'POST', path: '/orders' })
    expect(sent(calls)[0].body).toEqual({ type: 'Sales', uom: 'L15', unitPrice: null, quantity: 4000, externalId: null, partnerId: 2, productId: 1, materialId: null, deliveryAddress: null, validTo: null, stockOwnerId: null, contract: false, exactQuantity: false, internalProcurement: false, dutySuspended: false })
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(calls.filter((c) => c.path === '/lookups')).toHaveLength(1)
  })

  it('izmena šalje ceo zapis sa verzijom; brisanje traži potvrdu', async () => {
    const calls = open({ 'PUT /orders/2': (call) => call.body, 'DELETE /orders/1': () => null })
    const user = userEvent.setup()
    await user.click((await rowWith('SO-2')).getByRole('button', { name: 'Izmeni' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Izmena – Porudžbine' }))
    expect(dialog.getByLabelText('Ugovorna (neograničena količina)')).toBeChecked()
    await user.click(dialog.getByLabelText('Ugovorna (neograničena količina)'))
    await user.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ ...order(2, { exactQuantity: true }), contract: false, stockOwnerId: null, dutySuspended: false })
    await user.click((await rowWith('SO-1')).getByRole('button', { name: 'Obriši' }))
    expect(await screen.findByText('Obrisati zapis?')).toBeInTheDocument()
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Otkaži' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(sent(calls)).toHaveLength(1)
    await user.click((await rowWith('SO-1')).getByRole('button', { name: 'Obriši' }))
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    expect(await screen.findByText('Obrisano.')).toBeInTheDocument()
    expect(sent(calls)[1]).toMatchObject({ method: 'DELETE', path: '/orders/1' })
  })
})

describe('ekran Master podaci i oprema', () => {
  const unit = (id: number, registrationNumber: string, blocked: boolean) => ({ id, version: 1, name: 'Cisterna', carrierId: 5, registrationNumber, kind: 'Truck', tareKg: 8000, grossKg: 40000, massUom: 'kg', topLoading: false, bottomLoading: true, productKind: 'Liquid', blocked, tagSerial: null, compartments: [{ number: 1, capacityL: 9000 }, { number: 2, capacityL: 12000 }] })
  const person = (id: number, lastName: string, extra: object = {}) => ({ id, version: 1, firstName: 'Marko', lastName, carrierId: 5, type: 'TruckDriver', adrValidUntil: null, hasPin: true, pinFailedAttempts: 0, pinLockedUntilUtc: null, blocked: false, ...extra })
  const open = (path: string, extra: Record<string, (call: Call) => unknown> = {}) => {
    const calls = serve({
      'GET /companies': () => lookups.companies.map((c) => ({ ...c, version: 4, priority: null, externalId: null, locations: [] })),
      'GET /transport-units': () => [unit(1, 'NI 123-AA', false), unit(2, 'NI 456-BB', true)],
      'GET /persons': () => [person(1, 'Petrović'), person(2, 'Ilić', { pinLockedUntilUtc: '2999-01-01T10:00:00Z' }), person(3, 'Simić', { hasPin: false, adrValidUntil: '2020-05-01T00:00:00Z' })],
      'GET /lookups': () => lookups,
      ...extra,
    })
    openScreen(
      <Route
        path="maticni"
        element={
          <>
            <LookupsReader />
            <MasterDataPage />
          </>
        }
      />,
      { path, lookups },
    )
    return calls
  }

  it('kartica bira vrstu zapisa i čita njen spisak', async () => {
    const calls = open('/maticni')
    const user = userEvent.setup()
    expect(await screen.findByText('Supplier, Internal')).toBeInTheDocument()
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Kompanije', 'Materijali', 'Proizvodi', 'Osoblje', 'Jedinice drumskog transporta', 'Drumska vozila', 'Železničke kompozicije', 'Rezervoari', 'Utakačke ruke i dodela rezervoara'])
    await user.click(screen.getByRole('tab', { name: 'Jedinice drumskog transporta' }))
    expect((await rowWith('NI 123-AA')).getByText('9.000 / 12.000')).toBeInTheDocument()
    expect(calls.map((c) => c.path)).toContain('/transport-units')
  })

  it('posle izmene kompanije šifarnici se čitaju ponovo', async () => {
    const calls = open('/maticni', { 'PUT /companies/2': (call) => call.body })
    const user = userEvent.setup()
    await user.click((await rowWith('Jug Petrol')).getByRole('button', { name: 'Izmeni' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Izmena – Kompanije' }))
    await user.clear(dialog.getByLabelText('Prioritet u redu (1–3)'))
    await user.type(dialog.getByLabelText('Prioritet u redu (1–3)'), '2')
    await user.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ id: 2, name: 'Jug Petrol', types: 'Customer', version: 4, priority: 2, externalId: null, exciseNumber: null, locations: [] })
    expect(calls.filter((c) => c.path === '/lookups')).toHaveLength(2)
  })

  it('blokada jedinice traži razlog, skidanje blokade ne', async () => {
    const calls = open('/maticni?vrsta=transport-units', { 'POST /transport-units/1/block': () => ({}), 'POST /transport-units/2/block': () => ({}) })
    const user = userEvent.setup()
    await user.click((await rowWith('NI 123-AA')).getByRole('button', { name: 'Blokiraj NI 123-AA' }))
    const reason = await screen.findByRole('textbox', { name: 'Razlog blokade:' })
    expect(reason).toHaveValue('kvar')
    await user.clear(reason)
    await user.type(reason, 'istekla registracija{Enter}')
    await waitFor(() => expect(sent(calls)).toHaveLength(1))
    expect(sent(calls)[0].body).toEqual({ blocked: true, reason: 'istekla registracija' })
    await user.click((await rowWith('NI 456-BB')).getByRole('button', { name: 'Odblokiraj NI 456-BB' }))
    await waitFor(() => expect(sent(calls)).toHaveLength(2))
    expect(sent(calls)[1].body).toEqual({ blocked: false, reason: '' })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('osoblje: stanje PIN-a i skidanje blokade samo kome je PIN blokiran', async () => {
    const calls = open('/maticni?vrsta=persons', { 'POST /persons/2/pin/unlock': () => null })
    const user = userEvent.setup()
    expect((await rowWith('Marko Petrović')).getByText('postavljen')).toBeInTheDocument()
    expect((await rowWith('Marko Petrović')).queryByRole('button', { name: 'Odblokiraj PIN' })).not.toBeInTheDocument()
    expect((await rowWith('Marko Simić')).getByText('1. 5. 2020.')).toHaveClass('pill', 'bad')
    const locked = await rowWith('Marko Ilić')
    expect(locked.getByText(/^blokiran do/)).toBeInTheDocument()
    await user.click(locked.getByRole('button', { name: 'Odblokiraj PIN' }))
    expect(await screen.findByText('Blokada PIN-a je skinuta.')).toBeInTheDocument()
    expect(sent(calls)[0]).toMatchObject({ method: 'POST', path: '/persons/2/pin/unlock' })
  })
})
