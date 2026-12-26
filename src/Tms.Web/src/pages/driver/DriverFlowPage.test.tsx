import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { DriverFlowPage } from './DriverFlowPage'

const lookups = {
  transportUnits: [
    { id: 1, registrationNumber: 'NI 123-AA', tagSerial: 'TAG-1001', kind: 'Truck' },
    { id: 2, registrationNumber: 'NI 456-BB', tagSerial: 'TAG-1002', kind: 'Truck' },
    { id: 9, registrationNumber: 'PRIKOLICA', tagSerial: null, kind: 'Trailer' },
  ],
}
const plan = [{ compartmentNo: 1, segmentNumber: 1, sequence: 1, arm: 'A1L-1', armId: 11 }, { compartmentNo: 2, segmentNumber: 2, sequence: 1, arm: 'A1L-3', armId: 13 }]
const entry = (status: string, extra: object = {}) => ({
  entry: { id: 4, shipmentId: 104, queueNumber: 7, priority: 9, status, bayId: 1, slotReleased: false, waitingReason: null, plan: [], ...extra },
  shipmentNumber: 'U-000004',
  registration: 'NI 123-AA',
  bay: 'A1L',
  progress: 35,
  plan,
})
const kiosk = [{ shipmentId: 104, number: 'U-000004', status: 'Created', driver: 'Marko Petrović', pinRequired: true, vehicle: 'NI 123-AA', problems: ['Vozaču je istekao ADR.'], segments: [{ compartment: 1, product: 'Evro dizel (ED)', quantityL15: 8000, customer: 'Jug Petrol', address: null }] }]

function open(entries: unknown[], extra: Record<string, (call: Call) => unknown> = {}, path = '/vozac') {
  const calls = serve({ 'GET /queue': () => ({ settings: {}, entries }), 'POST /kiosk/check-in': () => kiosk, ...extra })
  openScreen(<Route path="vozac" element={<DriverFlowPage />} />, { path, lookups })
  return calls
}
const headings = () => screen.queryAllByRole('heading', { level: 2 }).map((h) => h.textContent)
const actions = (calls: Call[]) => calls.filter((c) => c.method !== 'GET' && c.path !== '/kiosk/check-in')

describe('ekran Tok vozila', () => {
  it('sa pravim uređajima na terenu ekran ne radi ništa: nema ručnog slanja njihovih događaja', async () => {
    const calls = serve({})
    openScreen(<Route path="vozac" element={<DriverFlowPage />} />, { path: '/vozac', lookups, simulation: true, fieldDevices: 'Production' })
    expect(await screen.findByText('Uređaji na terenu su u produkcionom režimu; tok vozila se ne može prolaziti ručno.')).toBeInTheDocument()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
    expect(calls).toEqual([])
  })

  it('vozilo koje nije u redu: kartica na kiosku daje naloge koji ga čekaju; potvrda šalje PIN', async () => {
    const calls = open([], { 'POST /kiosk/confirm': () => ({ queueNumber: 7 }) })
    const user = userEvent.setup()
    expect(await screen.findByText('NI 123-AA · Marko Petrović')).toBeInTheDocument()
    expect(screen.getByText('Vozaču je istekao ADR.')).toHaveClass('pill', 'bad')
    expect(screen.getByText('8.000')).toBeInTheDocument()
    expect(calls.find((c) => c.path === '/kiosk/check-in')?.body).toEqual({ tagSerial: 'TAG-1001' })
    await user.type(screen.getByLabelText('PIN vozača za nalog U-000004'), '1234')
    await user.click(screen.getByRole('button', { name: 'Potvrđujem podatke' }))
    expect(await screen.findByText('Redni broj 7.')).toBeInTheDocument()
    expect(actions(calls)[0]).toMatchObject({ path: '/kiosk/confirm', body: { shipmentId: 104, pin: '1234' } })
  })

  it('vozilo sa dva naloga i vozačem bez PIN-a: svaki nalog ima svoju potvrdu, a PIN se ne traži', async () => {
    const two = [
      { ...kiosk[0], pinRequired: false, problems: [] },
      { ...kiosk[0], shipmentId: 105, number: 'U-000005', pinRequired: false, problems: [] },
    ]
    const calls = open([], { 'POST /kiosk/check-in': () => two, 'POST /kiosk/confirm': () => ({ queueNumber: 8 }) })
    const user = userEvent.setup()
    expect(await screen.findByText('U-000005')).toBeInTheDocument()
    expect(screen.getAllByText('Vozač nema PIN.')).toHaveLength(2)
    expect(screen.queryByPlaceholderText('PIN')).not.toBeInTheDocument()
    await user.click(screen.getAllByRole('button', { name: 'Potvrđujem podatke' })[1])
    expect(await screen.findByText('Redni broj 8.')).toBeInTheDocument()
    expect(actions(calls)[0]).toMatchObject({ path: '/kiosk/confirm', body: { shipmentId: 105, pin: '' } })
  })

  it('nudi se samo vozilo sa karticom; izbor drugog vozila očitava njegovu karticu', async () => {
    const calls = open([entry('Called')])
    const user = userEvent.setup()
    const select = await screen.findByLabelText('Vozilo (kartica)')
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['NI 123-AA · TAG-1001', 'NI 456-BB · TAG-1002'])
    // NI 123-AA je u redu, pa se za njega kiosk ne pita.
    expect(calls.some((c) => c.path === '/kiosk/check-in')).toBe(false)
    await user.selectOptions(select, 'NI 456-BB · TAG-1002')
    await waitFor(() => expect(calls.find((c) => c.path === '/kiosk/check-in')?.body).toEqual({ tagSerial: 'TAG-1002' }))
  })

  it.each<[status: string, expected: string[]]>([
    ['Waiting', []],
    ['Called', ['2. Ulazna rampa', '3. Ostrvo: uzemljenje i kartica vozila']],
    ['Entered', ['3. Ostrvo: uzemljenje i kartica vozila', '6. Izlaz']],
    ['AtBay', ['4. Računar protoka: izbor komore', '6. Izlaz']],
    ['Loading', ['4. Računar protoka: izbor komore']],
    ['Loaded', ['5. Mesto štampe: preuzimanje otpremnice', '6. Izlaz']],
    ['DocumentsIssued', ['6. Izlaz']],
  ])('koraci prate status vozila u redu: %s', async (status, expected) => {
    open([entry(status)])
    expect(await screen.findByText('Red. br. 7')).toBeInTheDocument()
    expect(headings()).toEqual(expected)
  })

  it('čitači šalju karticu izabranog vozila; ostrvo i komora nose podatke iz reda', async () => {
    const calls = open([entry('Called')], { 'POST /devices/plate': () => ({ message: 'Rampa otvorena za NI 123-AA.' }), 'POST /devices/card': () => ({ message: 'Vozilo identifikovano na ostrvu A1L.' }) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'LPR kamera očitava tablice' }))
    expect(await screen.findByText('Rampa otvorena za NI 123-AA.')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Kartica na ostrvu A1L' }))
    expect(await screen.findByText('Vozilo identifikovano na ostrvu A1L.')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Kartica na čitaču rampe' }))
    await waitFor(() => expect(actions(calls)).toHaveLength(3))
    expect(actions(calls).map((c) => c.body)).toEqual([{ registration: 'NI 123-AA' }, { reader: 'Island', tagSerial: 'TAG-1001', bayId: 1 }, { reader: 'EntryBarrier', tagSerial: 'TAG-1001' }])
  })

  it('na ostrvu se bira komora; svaka ide na ruku iz plana', async () => {
    const calls = open([entry('AtBay')], { 'POST /loading/start': () => ({}) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Komora 2 → A1L-3' }))
    expect(await screen.findByText('Utovar odobren.')).toBeInTheDocument()
    expect(actions(calls)[0]).toMatchObject({ path: '/loading/start', body: { bayId: 1, compartmentNo: 2, shipmentId: 104 } })
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '35')
  })
})
