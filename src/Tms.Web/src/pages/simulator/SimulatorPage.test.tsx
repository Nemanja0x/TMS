import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { SimulatorPage } from './SimulatorPage'

const lookups = { tanks: [{ id: 1, name: 'T1', materialId: 1 }, { id: 6, name: 'T6', materialId: 2 }] }
const settings = { flowLitersPerSecond: 500, temperatureC: 18.5, receiptDeviationPercent: -0.15, tankDeviationPercent: -0.05, erpOnline: true }
const sim = {
  settings,
  events: [{ atUtc: '2026-03-05T08:07:03Z', device: 'Rampa ulaz', text: 'Rampa otvorena za NI 123-AA.' }],
  erpMessages: [],
  lights: [],
  runs: [{ armId: 11, armName: 'FKIC A1L-1', reference: 'U-000001-1-abc', target: 8000, loaded: 1250 }],
}
const posting = (id: number, status: string) => ({ id, version: 1, kind: 'GoodsIssue', shipmentId: 1, payload: `{"shipment":"U-00000${id}"}`, status, createdUtc: '2026-03-05T08:10:00Z', attempts: id, error: null })

function open(extra: Record<string, (call: Call) => unknown> = {}, simulation = true) {
  const calls = serve({ 'GET /sim': () => sim, 'GET /erp/postings': () => [posting(2, 'Failed'), posting(1, 'Sent')], ...extra })
  openScreen(<Route path="simulator" element={<SimulatorPage />} />, { path: '/simulator', lookups, simulation })
  return calls
}
const sent = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')
const card = async (title: string) => within((await screen.findByRole('heading', { name: title })).closest('.card') as HTMLElement)

describe('ekran Simulator opreme', () => {
  it('u produkciji je isključen i ne poziva simulator', async () => {
    const calls = open({}, false)
    expect(await screen.findByText('Svi portovi su u produkcionom režimu; simulator je isključen.')).toBeInTheDocument()
    expect(calls).toEqual([])
  })

  it('podešavanja simulacije se čuvaju', async () => {
    const calls = open({ 'PUT /sim/settings': (call) => call.body })
    const user = userEvent.setup()
    const form = await card('Podešavanja simulacije')
    await user.clear(form.getByLabelText('Brzina točenja (L/s)'))
    await user.type(form.getByLabelText('Brzina točenja (L/s)'), '2.5')
    await user.click(form.getByLabelText('ERP dostupan'))
    await user.click(form.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ ...settings, flowLitersPerSecond: 2.5, erpOnline: false })
  })

  it('točenje u toku: zaustavljanje i dve vrste kvara', async () => {
    const calls = open({ 'POST /sim/arms/11/fault': () => null })
    const user = userEvent.setup()
    const runs = await card('Točenja u toku')
    expect(runs.getByText('1.250 / 8.000')).toBeInTheDocument()
    await user.click(runs.getByRole('button', { name: 'Vozač staje' }))
    expect(await screen.findByText('Točenje zaustavljeno.')).toBeInTheDocument()
    await user.click(runs.getByRole('button', { name: 'Kvar' }))
    await user.click(runs.getByRole('button', { name: 'Kvar + nevalidno merenje' }))
    await waitFor(() => expect(sent(calls)).toHaveLength(3))
    expect(sent(calls).map((c) => c.body)).toEqual([{}, { text: 'Gubitak uzemljenja', invalidMeasurement: false }, { text: 'Kvar mernog sistema', invalidMeasurement: true }])
  })

  it('pomeranje izmerenog stanja ide na izabrani rezervoar', async () => {
    const calls = open({ 'POST /sim/tanks/6/offset': () => null })
    const user = userEvent.setup()
    const runs = await card('Točenja u toku')
    expect(runs.getByLabelText('Pomeraj u litrima')).toHaveValue(-200)
    await user.selectOptions(runs.getByLabelText('Rezervoar'), 'T6')
    await user.clear(runs.getByLabelText('Pomeraj u litrima'))
    await user.type(runs.getByLabelText('Pomeraj u litrima'), '120')
    await user.click(runs.getByRole('button', { name: 'Primeni (L)' }))
    expect(await screen.findByText('Izmereno stanje pomereno.')).toBeInTheDocument()
    expect(sent(calls)[0]).toMatchObject({ path: '/sim/tanks/6/offset', body: { deltaL: 120 } })
  })

  it('nalog iz ERP-a: neispravan JSON se ne šalje; posle slanja stiže nov primer', async () => {
    const calls = open({ 'POST /erp/loading-orders': () => ({ number: 'U-000009', status: 'Created' }) })
    const user = userEvent.setup()
    const box = (await card('ERP šalje nalog za utovar')).getByLabelText('Nalog za utovar (JSON)') as HTMLTextAreaElement
    const first = box.value
    expect(JSON.parse(first)).toMatchObject({ invalid: false, vehicleRegistration: 'NI 456-BB', items: [{ productCode: 'ED', quantityL15: 9000 }, { productCode: 'BMB95', exactQuantity: true }] })
    await user.clear(box)
    await user.type(box, '{{"shipmentNumber":')
    await user.click(screen.getByRole('button', { name: 'Pošalji u TMS' }))
    expect(await screen.findByText(/^Neispravan JSON:/)).toBeInTheDocument()
    expect(sent(calls)).toEqual([])
    await user.clear(box)
    await user.click(box)
    await user.paste(first)
    await user.click(screen.getByRole('button', { name: 'Pošalji u TMS' }))
    expect(await screen.findByText('Primljen nalog U-000009 (Kreirano).')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual(JSON.parse(first))
    await waitFor(() => expect(box.value).not.toBe(first))
  })

  it('poruke prema ERP-u: sadržaj se otvara u prozoru, ponavlja se samo neuspela', async () => {
    const calls = open({ 'POST /erp/postings/2/retry': () => null })
    const user = userEvent.setup()
    const messages = await card('Poruke prema ERP-u')
    expect(messages.getAllByRole('button', { name: 'Ponovi' })).toHaveLength(1)
    await user.click(messages.getAllByRole('button', { name: 'Sadržaj' })[1])
    expect(within(await screen.findByRole('dialog', { name: 'GoodsIssue' })).getByText('{"shipment":"U-000001"}')).toBeInTheDocument()
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    await user.click(messages.getByRole('button', { name: 'Ponovi' }))
    expect(await screen.findByText('Poslato.')).toBeInTheDocument()
    expect(sent(calls)[0]).toMatchObject({ method: 'POST', path: '/erp/postings/2/retry' })
  })
})
