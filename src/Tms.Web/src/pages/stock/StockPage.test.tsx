import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { StockPage } from './StockPage'

const lookups = {
  companies: [{ id: 1, name: 'Naša kompanija', types: 'Internal' }, { id: 2, name: 'Jug Petrol', types: 'Customer' }],
  materials: [{ id: 1, name: 'Dizel ED', group: 'Diesel' }, { id: 8, name: 'Aditiv X', group: 'Additive' }, { id: 9, name: 'Marker', group: 'Marker' }],
  tanks: [{ id: 1, name: 'R-1', materialId: 1 }, { id: 2, name: 'R-2', materialId: 1 }, { id: 3, name: 'R-3', materialId: 1 }, { id: 20, name: 'RA-1', materialId: 8 }],
}
const tank = (tankId: number, name: string, differenceL: number, unassignedL = 0) => ({ tankId, name, materialId: 1, material: 'Dizel ED', capacityL: 100000, inService: true, bookedL: 50000, unassignedL, measuredL: 50000 + differenceL, levelMm: 4200, temperatureC: 15, differenceL, openSublots: 2 })
const sublot = (id: number, tankId: number, remainingQuantity: number, extra: object = {}) => ({ id, version: 1, number: `SL-${id}`, tankId, materialId: 1, ownerId: 1, createdUtc: '2026-03-01T08:00:00Z', receivedQuantity: 30000, remainingQuantity, active: true, closed: false, origin: null, ...extra })
const transfer = (id: number, status: string, extra: object = {}) => ({ id, version: 1, number: `TR-${id}`, status, ownerId: 1, materialId: 1, orderedQuantity: 5000, sourceTankId: 1, sourceSublotId: 11, destinationTankId: 2, reference: 'Destination', transferredQuantity: null, manual: false, ...extra })
const additive = (id: number, status: string, extra: object = {}) => ({ id, version: 1, number: `AD-${id}`, status, materialId: 8, tankId: 20, declaredVolumeL: 1000, receivedVolumeL: null, documentId: null, ...extra })

const data = {
  // R-1 ima manjak, R-2 višak, R-3 je u granici od jednog litra.
  tanks: [tank(1, 'R-1', -120.4), tank(2, 'R-2', 35, 800), tank(3, 'R-3', 0.6)],
  sublots: [sublot(11, 1, 9000), sublot(12, 1, 21000), sublot(13, 1, 40000, { active: false }), sublot(14, 1, 50000, { closed: true }), sublot(21, 2, 600), sublot(22, 2, 12000)],
  unassigned: [{ id: 7, reference: 'U-000009-1', unassigned: [{ sublotId: 0, materialId: 1, tankId: 2, quantity: 800 }] }],
  adjustments: [{ id: 1, kind: 'SublotClosing', atUtc: '2026-03-02T10:00:00Z', tankId: 1, materialId: 1, partnerId: 1, quantity: 12.5, operator: 'Olga' }],
  transfers: [transfer(1, 'Created'), transfer(2, 'InProgress'), transfer(3, 'Completed', { transferredQuantity: 4990.5, reference: 'Source' }), transfer(4, 'Completed', { manual: true, sourceSublotId: 99 })],
  additives: [additive(1, 'Created'), additive(2, 'InProgress'), additive(3, 'Completed', { receivedVolumeL: 990.5, documentId: 55 })],
}

function open(extra: Record<string, (call: Call) => unknown> = {}, path = '/zalihe') {
  const calls = serve({
    'GET /stock/tanks': () => data.tanks,
    'GET /stock/sublots': () => data.sublots,
    'GET /stock/unassigned': () => data.unassigned,
    'GET /stock/adjustments': () => data.adjustments,
    'GET /transfers': () => data.transfers,
    'GET /additive-receipts': () => data.additives,
    ...extra,
  })
  openScreen(<Route path="zalihe" element={<StockPage />} />, { path, lookups })
  return calls
}
const sent = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')
const card = async (title: RegExp) => within((await screen.findByRole('heading', { name: title })).closest('.card') as HTMLElement)
const rowWith = async (title: RegExp, text: string) => within((await card(title)).getByText(text).closest('tr')!)
const answer = async (user: ReturnType<typeof userEvent.setup>, text?: string) => {
  const input = await screen.findByRole('textbox')
  if (text !== undefined) {
    await user.clear(input)
    if (text) await user.type(input, text)
  }
  await user.click(screen.getByRole('button', { name: 'U redu' }))
}

describe('ekran Zalihe i poravnanje', () => {
  it('poravnanje se nudi samo kada je razlika litar ili više: manjak je gubitak, višak dobitak', async () => {
    open()
    expect((await rowWith(/^Rezervoari/, 'R-1')).getByRole('button', { name: 'Gubitak' })).toBeInTheDocument()
    expect((await rowWith(/^Rezervoari/, 'R-1')).queryByRole('button', { name: 'Dobitak' })).not.toBeInTheDocument()
    expect((await rowWith(/^Rezervoari/, 'R-2')).getByRole('button', { name: 'Dobitak' })).toBeInTheDocument()
    expect((await rowWith(/^Rezervoari/, 'R-3')).queryByRole('button')).not.toBeInTheDocument()
    expect((await rowWith(/^Rezervoari/, 'R-2')).getByText('800')).toBeInTheDocument()
  })

  it('rezervoar bez merenja ostaje u pregledu sa knjiženim stanjem i razlogom; poravnanje mu se ne nudi', async () => {
    const reason = 'Merenje rezervoara R-2 nije dostupno: signal Level ima kvalitet BadSensorFailure.'
    open({ 'GET /stock/tanks': () => [data.tanks[0], { ...data.tanks[1], measuredL: null, levelMm: null, temperatureC: null, differenceL: null, measurementError: reason }] })
    const row = await rowWith(/^Rezervoari/, 'R-2')
    expect(row.getByText('50.000')).toBeInTheDocument()
    expect(row.queryByRole('button')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(`Merenje nije dostupno za: R-2. ${reason} Knjiženo stanje je prikazano`)
    // Rezervoar čije merenje radi se poravnava kao i inače.
    expect((await rowWith(/^Rezervoari/, 'R-1')).getByRole('button', { name: 'Gubitak' })).toBeInTheDocument()
  })

  it('kada nema nijednog merenja (prekid veze sa automatikom), pregled i dalje pokazuje knjiženo stanje', async () => {
    const reason = 'Merenje rezervoara R-1 nije dostupno. Nema veze sa sistemom automatike.'
    open({ 'GET /stock/tanks': () => data.tanks.map((t) => ({ ...t, measuredL: null, levelMm: null, temperatureC: null, differenceL: null, measurementError: reason })) })
    expect((await rowWith(/^Rezervoari/, 'R-1')).getByText('50.000')).toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent('Merenja rezervoara trenutno nisu dostupna. Knjiženo stanje je prikazano')
    expect(screen.getByRole('alert')).toHaveAttribute('title', reason)
    expect(screen.queryByRole('button', { name: 'Gubitak' })).not.toBeInTheDocument()
  })

  it('gubitak ide na aktivan sublot sa najviše robe, na teret interne kompanije', async () => {
    const calls = open({ 'POST /stock/reconcile/loss': () => ({}) })
    const user = userEvent.setup()
    await user.click((await rowWith(/^Rezervoari/, 'R-1')).getByRole('button', { name: 'Gubitak' }))
    // Neaktivan (SL-13) i zatvoren (SL-14) imaju više robe, ali se na njih ne knjiži.
    expect(await screen.findByText('Gubitak u R-1 sa sublot-a SL-12 (L15):')).toBeInTheDocument()
    expect(screen.getByRole('textbox')).toHaveValue('120.4')
    await answer(user, '118,5')
    expect(await screen.findByText('Gubitak proknjižen.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ sublotId: 12, quantity: 118.5, partnerId: 1, note: 'poravnanje' })
  })

  it('dobitak ide na rezervoar; bez unete količine se ne knjiži ništa', async () => {
    const calls = open({ 'POST /stock/reconcile/gain': () => ({}) })
    const user = userEvent.setup()
    await user.click((await rowWith(/^Rezervoari/, 'R-2')).getByRole('button', { name: 'Dobitak' }))
    await answer(user, '')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(sent(calls)).toEqual([])
    await user.click((await rowWith(/^Rezervoari/, 'R-2')).getByRole('button', { name: 'Dobitak' }))
    await answer(user)
    expect(await screen.findByText('Dobitak proknjižen.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ tankId: 2, quantity: 35, note: 'poravnanje' })
  })

  it('klik na rezervoar sužava sublot-ove; ponovni klik ili „svi rezervoari" vraća sve', async () => {
    open()
    const user = userEvent.setup()
    const sublots = () => card(/^Sublot-ovi/)
    expect((await sublots()).getAllByRole('row')).toHaveLength(7)
    await user.click((await card(/^Rezervoari/)).getByRole('link', { name: 'R-2' }))
    expect(await screen.findByRole('heading', { name: /Sublot-ovi – R-2/ })).toBeInTheDocument()
    expect((await sublots()).getAllByRole('row')).toHaveLength(3)
    await user.click((await sublots()).getByRole('button', { name: 'svi rezervoari' }))
    expect((await sublots()).getAllByRole('row')).toHaveLength(7)
  })

  it('zatvoren sublot nema radnje; zatvaranje traži potvrdu', async () => {
    const calls = open({ 'POST /stock/sublots/11/close': () => ({}), 'POST /stock/sublots/13/active': () => ({}) })
    const user = userEvent.setup()
    expect((await rowWith(/^Sublot-ovi/, 'SL-14')).queryByRole('button')).not.toBeInTheDocument()
    await user.click((await rowWith(/^Sublot-ovi/, 'SL-13')).getByRole('button', { name: 'Aktiviraj' }))
    await waitFor(() => expect(sent(calls)).toHaveLength(1))
    expect(sent(calls)[0]).toMatchObject({ path: '/stock/sublots/13/active', body: { active: true } })
    await user.click((await rowWith(/^Sublot-ovi/, 'SL-11')).getByRole('button', { name: 'Zatvori sublot SL-11' }))
    expect(await screen.findByText('Zatvoriti sublot SL-11? Ostatak 9.000 L15 se knjiži na internu kompaniju.')).toBeInTheDocument()
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Otkaži' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(sent(calls)).toHaveLength(1)
    await user.click((await rowWith(/^Sublot-ovi/, 'SL-11')).getByRole('button', { name: 'Zatvori sublot SL-11' }))
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    expect(await screen.findByText('Sublot zatvoren.')).toBeInTheDocument()
    expect(sent(calls)[1]).toMatchObject({ path: '/stock/sublots/11/close', body: { partnerId: 1, note: 'zatvaranje' } })
  })

  it('transakciji bez sublot-a se nudi samo aktivan sublot istog materijala sa dovoljno robe', async () => {
    const calls = open({ 'POST /stock/transactions/7/assign': () => ({}) })
    const user = userEvent.setup()
    const row = await rowWith(/^Transakcije bez sublot-a/, 'U-000009-1')
    expect(row.getByText('Dizel ED 800 L (R-2)')).toBeInTheDocument()
    // SL-21 ima samo 600 L, SL-13 nije aktivan, SL-14 je zatvoren.
    expect(within(row.getByRole('combobox')).getAllByRole('option').map((o) => o.textContent)).toEqual(['Dodeli sublot…', 'SL-11 (9.000)', 'SL-12 (21.000)', 'SL-22 (12.000)'])
    await user.selectOptions(row.getByRole('combobox'), 'SL-22 (12.000)')
    expect(await screen.findByText('Sublot dodeljen.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ materialId: 1, sublotId: 22 })
  })

  it('transfer: radnje po statusu i po čemu je knjižen', async () => {
    open()
    const names = async (number: string) => (await rowWith(/^Transferi/, number)).queryAllByRole('button').map((b) => b.textContent)
    expect(await names('TR-1')).toEqual(['Start', 'Ručni unos', 'Obriši'])
    expect(await names('TR-2')).toEqual(['Stop', 'Ručni unos', 'Otkaži'])
    expect(await names('TR-3')).toEqual([])
    expect((await rowWith(/^Transferi/, 'TR-3')).getByText('izvornom rezervoaru')).toBeInTheDocument()
    expect((await rowWith(/^Transferi/, 'TR-4')).getByText('ručnom unosu')).toBeInTheDocument()
    expect((await rowWith(/^Transferi/, 'TR-1')).getByText('R-1 · SL-11')).toBeInTheDocument()
    // Sublot koga više nema u spisku prikazuje se šifrom.
    expect((await rowWith(/^Transferi/, 'TR-4')).getByText('R-1 · #99')).toBeInTheDocument()
  })

  it('blokiran start bez prava premošćenja: razlog se ne traži, a poruka kaže ko može da premosti', async () => {
    const calls = open({})
    const plain = globalThis.fetch
    const bodies: unknown[] = []
    globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== '/api/transfers/1/start') return plain(input, init)
      bodies.push(JSON.parse(String(init?.body)))
      return new Response(JSON.stringify({ error: 'Rezervoar R-2 nije spreman za prijem.', details: ['OVERRIDE_REQUIRED'] }), { status: 409 })
    }) as typeof fetch
    try {
      const user = userEvent.setup()
      await user.click((await rowWith(/^Transferi/, 'TR-1')).getByRole('button', { name: 'Start' }))
      expect(await screen.findByText('Rezervoar R-2 nije spreman za prijem. Za premošćenje je potrebno posebno pravo (vođa smene).')).toBeInTheDocument()
      expect(screen.queryByText(/Razlog premošćenja:/)).not.toBeInTheDocument()
      expect(bodies).toEqual([{}])
      expect(calls.length).toBeGreaterThan(0)
    } finally {
      globalThis.fetch = plain
    }
  })

  it('start transfera koji servis blokira: razlog premošćenja pa ponovni start', async () => {
    const bodies: unknown[] = []
    const calls = serve({
      'GET /stock/tanks': () => data.tanks,
      'GET /stock/sublots': () => data.sublots,
      'GET /stock/unassigned': () => [],
      'GET /stock/adjustments': () => [],
      'GET /transfers': () => data.transfers,
      'GET /additive-receipts': () => [],
    })
    const plain = globalThis.fetch
    // Prvi start servis odbija sa oznakom da je premošćenje moguće; drugi (sa razlogom) prolazi.
    globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== '/api/transfers/1/start') return plain(input, init)
      const body = JSON.parse(String(init?.body))
      bodies.push(body)
      return body.overrideReason ? new Response('{}', { status: 200 }) : new Response(JSON.stringify({ error: 'Rezervoar R-2 nije spreman za prijem.', details: ['OVERRIDE_REQUIRED'] }), { status: 409 })
    }) as typeof fetch
    try {
      openScreen(<Route path="zalihe" element={<StockPage />} />, { path: '/zalihe', lookups, permissions: ['override'] })
      const user = userEvent.setup()
      await user.click((await rowWith(/^Transferi/, 'TR-1')).getByRole('button', { name: 'Start' }))
      expect(await screen.findByText(/Rezervoar R-2 nije spreman za prijem\.\s+Razlog premošćenja:/)).toBeInTheDocument()
      await answer(user, 'kontrolisano dopunjavanje')
      expect(await screen.findByText('Blokada premošćena.')).toBeInTheDocument()
      expect(bodies).toEqual([{}, { overrideReason: 'kontrolisano dopunjavanje' }])
      expect(calls.length).toBeGreaterThan(0)
    } finally {
      globalThis.fetch = plain
    }
  })

  it('ručni unos i stop javljaju prenetu količinu', async () => {
    const calls = open({ 'POST /transfers/1/manual': () => ({}), 'POST /transfers/2/stop': () => ({ transferredQuantity: 4987.25 }) })
    const user = userEvent.setup()
    await user.click((await rowWith(/^Transferi/, 'TR-2')).getByRole('button', { name: 'Stop' }))
    expect(await screen.findByText('Preneto 4.987,3 L15.')).toBeInTheDocument()
    await user.click((await rowWith(/^Transferi/, 'TR-1')).getByRole('button', { name: 'Ručni unos' }))
    expect(await screen.findByText('Preneta količina za TR-1 (L15):')).toBeInTheDocument()
    await answer(user, '4950')
    expect(await screen.findByText('Transfer zaključen.')).toBeInTheDocument()
    expect(sent(calls)[1]).toMatchObject({ path: '/transfers/1/manual', body: { quantity: 4950 } })
  })

  it('prijem aditiva: radnje po statusu, razlika i izveštaj', async () => {
    open()
    const names = async (number: string) => (await rowWith(/^Prijem aditiva/, number)).queryAllByRole('button').map((b) => b.textContent)
    expect(await names('AD-1')).toEqual(['Start', 'Otkaži'])
    expect(await names('AD-2')).toEqual(['Stop', 'Otkaži'])
    const done = await rowWith(/^Prijem aditiva/, 'AD-3')
    expect(done.getByText('9,5')).toBeInTheDocument()
    expect(done.getByRole('link', { name: 'Izveštaj' })).toHaveAttribute('href', '/api/documents/55/html')
  })

  it('novi transfer: izvorni rezervoar, materijal i vlasnik slede iz izabranog sublot-a', async () => {
    const calls = open({ 'POST /transfers': () => ({ number: 'TR-9' }) })
    const user = userEvent.setup()
    await user.click((await card(/^Transferi/)).getByRole('button', { name: '+ Novi transfer' }))
    const dialog = within(await screen.findByRole('dialog'))
    // Nudi se samo aktivan, otvoren sublot u kome ima robe.
    expect(within(dialog.getByLabelText('Izvorni sublot *')).getAllByRole('option').map((o) => o.textContent)).toEqual(['–', 'R-1 · SL-11 · Dizel ED · 9.000 L15', 'R-1 · SL-12 · Dizel ED · 21.000 L15', 'R-2 · SL-21 · Dizel ED · 600 L15', 'R-2 · SL-22 · Dizel ED · 12.000 L15'])
    await user.selectOptions(dialog.getByLabelText('Izvorni sublot *'), 'R-2 · SL-22 · Dizel ED · 12.000 L15')
    await user.selectOptions(dialog.getByLabelText('Odredišni rezervoar *'), 'R-3 · Dizel ED')
    await user.type(dialog.getByLabelText('Naručena količina L15 *'), '3000')
    await user.click(dialog.getByRole('button', { name: 'Kreiraj transfer' }))
    expect(await screen.findByText('Kreiran transfer TR-9.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ sourceSublotId: 22, destinationTankId: 3, orderedQuantity: 3000, reference: 'Destination', note: null, sourceTankId: 2, materialId: 1, ownerId: 1 })
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })

  it('novi prijem aditiva: nude se samo aditivi i njihovi rezervoari; prazan rezervoar je automatska dodela', async () => {
    const calls = open({ 'POST /additive-receipts': () => ({ number: 'AD-9', tankId: 20 }) })
    const user = userEvent.setup()
    await user.click((await card(/^Prijem aditiva/)).getByRole('button', { name: '+ Novi prijem' }))
    const dialog = within(await screen.findByRole('dialog'))
    expect(within(dialog.getByLabelText('Aditiv *')).getAllByRole('option').map((o) => o.textContent)).toEqual(['–', 'Aditiv X', 'Marker'])
    expect(within(dialog.getByLabelText('Rezervoar (prazno = automatska dodela)')).getAllByRole('option').map((o) => o.textContent)).toEqual(['–', 'RA-1 · Aditiv X'])
    await user.selectOptions(dialog.getByLabelText('Aditiv *'), 'Aditiv X')
    await user.type(dialog.getByLabelText('Deklarisana zapremina L *'), '1000')
    await user.click(dialog.getByRole('button', { name: 'Kreiraj prijem' }))
    expect(await screen.findByText('Kreiran prijem AD-9 u RA-1.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ materialId: 8, tankId: 0, declaredVolumeL: 1000, declaredMassKg: null, supplierDocumentNumber: null, note: null, ownerId: null })
  })
})
