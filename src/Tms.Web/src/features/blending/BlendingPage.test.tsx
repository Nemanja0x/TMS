import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { BlendingPage } from './BlendingPage'

const component = (extra: object = {}) => ({ line: 1, sourceTankId: 1, materialId: 5, ownerId: 9, plannedL15: 1000, actualL15: null, bookedUtc: null, bookedBy: null, ...extra })
const order = (extra: object = {}) => ({ id: 3, version: 7, number: 'M-000003', status: 'Draft', tankId: 2, materialId: 5, components: [component()], mixingMinutes: 60, note: null, createdUtc: '2026-03-10T08:00:00Z', createdBy: 'Olga', approvedUtc: null, approvedBy: null, approvalReason: null, measuredStartL: null, measuredEndL: null, cancelReason: null, ...extra })
const estimate = (extra: object = {}) => ({ property: 'Sumpor', unit: 'mg/kg', value: 8, kind: 'Mass', hasRule: false, approximate: false, min: null, max: 10, state: 'Ok', note: 'po masi', labValue: null, ...extra })
const view = (o: object, extra: object = {}) => ({ order: o, tank: 'T2', material: 'Dizel', heelL15: 0, roomL: 5000, findings: [], estimates: [], notes: [], trace: [], bio: [], mixedFromUtc: null, ...extra })
const lookups = { tanks: [{ id: 1, name: 'T1' }, { id: 2, name: 'T2' }], materials: [{ id: 5, name: 'Dizel' }, { id: 6, name: 'Lož ulje' }], companies: [{ id: 9, name: 'Vlasnik' }] }
const ALL = ['blending.manage', 'blending.approve']

function open(tab: string, routes: Record<string, (call: Call) => unknown>, permissions = ALL) {
  const calls = serve({ 'GET /blending/orders': () => [], 'GET /blending/cargo': () => [], ...routes })
  openScreen(<Route path="mesanje" element={<BlendingPage />} />, { path: `/mesanje?strana=${tab}`, permissions, lookups })
  return calls
}

describe('ekran Mešanje', () => {
  it('odobrenje sa primedbom traži razlog, a približan račun je obeležen', async () => {
    const calls = open('nalozi', {
      'GET /blending/orders': () => [order()],
      'GET /blending/orders/3': () => view(order(), { findings: [{ level: 'Reason', text: 'Roba je odbijena.', advice: null }], estimates: [estimate(), estimate({ property: 'Tačka paljenja', value: 52, unit: '°C', approximate: true, state: 'Unknown' })] }),
      'POST /blending/orders/3/approve': () => order({ status: 'Approved' }),
    })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'M-000003' }))
    expect(await screen.findByText('Račun osobina (nije rezultat laboratorije)')).toBeInTheDocument()
    expect(screen.getByText(/≈ 52/)).toBeInTheDocument()
    expect(screen.getByText('ne ocenjuje se')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Odobri' }))
    await user.type(await screen.findByLabelText('Razlog:'), 'dorada{Enter}')
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ version: 7, reason: 'dorada' }))
  })

  it('nalog koji provera zaustavlja ne nudi odobrenje, a bez prava nema radnji', async () => {
    open('nalozi', { 'GET /blending/orders': () => [order()], 'GET /blending/orders/3': () => view(order(), { findings: [{ level: 'Stop', text: 'Nema mesta.', advice: null }] }) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'M-000003' }))
    expect(await screen.findByText('Nema mesta.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Odobri' })).toBeNull()
  })

  it('stvarna količina se šalje sa verzijom i rednim brojem sastojka', async () => {
    const running = order({ status: 'InProgress' })
    const calls = open('nalozi', { 'GET /blending/orders': () => [running], 'GET /blending/orders/3': () => view(running), 'POST /blending/orders/3/pumped': () => running })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'M-000003' }))
    await user.click(await screen.findByRole('button', { name: 'Upiši količinu' }))
    const input = await screen.findByLabelText('Stvarno prepumpano, L na 15 °C:')
    await user.clear(input)
    await user.type(input, '990,5{Enter}')
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ version: 7, line: 1, quantity: 990.5 }))
  })

  it('predlog pravi samo nacrt i kaže da nije nastao AI modelom', async () => {
    const draft = { tankId: 2, components: [{ sourceTankId: 1, ownerId: 9, plannedL15: 500 }], mixingMinutes: 0, note: null, version: 0 }
    const calls = open('predlozi', {
      'GET /blending/ideas': () => [{ tankId: 2, tank: 'T2', material: 'Dizel', problem: 'Sumpor: 12', kind: 'Blend', text: 'Pomešajte.', reason: 'Po računu.', saving: 1500, currency: 'EUR', estimates: [], draft, conversion: null }],
      'POST /blending/orders': () => order(),
    })
    const user = userEvent.setup()
    expect(await screen.findByText(/bez AI modela/)).toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: 'Napravi nacrt' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')).toMatchObject({ path: '/blending/orders', body: { tankId: 2, components: draft.components } }))
  })

  it('kada rešenja nema, piše zašto', async () => {
    open('predlozi', { 'GET /blending/ideas': () => [], 'POST /blending/optimize': () => ({ feasible: false, summary: 'Ne može.', cost: null, currency: 'EUR', estimates: [], conflicts: ['Sumpor: najbliže 12.'], warnings: [], draft: null, items: [], binding: [] }) })
    const user = userEvent.setup()
    await user.selectOptions(await screen.findByLabelText('Odredišni rezervoar *'), '2')
    await user.click(screen.getByRole('button', { name: 'Izračunaj' }))
    expect(await screen.findByText('Sumpor: najbliže 12.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Napravi nacrt' })).toBeNull()
  })

  it('zahtev za promenu kvaliteta se odobrava posebnim pravom', async () => {
    const c = { id: 4, version: 2, number: 'PK-000004', kind: 'Downgrade', status: 'Requested', sourceTankId: 1, sourceMaterialId: 5, targetTankId: 1, targetMaterialId: 6, ownerId: null, quantityL15: 800, reason: 'sumpor', sampleRequired: true, requestedUtc: '2026-03-10T08:00:00Z', requestedBy: 'Olga', decidedUtc: null, decidedBy: null, decisionNote: null }
    const calls = open('kvalitet', { 'GET /blending/conversions': () => [c], 'POST /blending/conversions/4/approve': () => c })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Odobri' }))
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    await waitFor(() => expect(calls.find((x) => x.method === 'POST')?.body).toEqual({ version: 2 }))
  })

  it('matrica spojivosti šalje korake kao spisak', async () => {
    const calls = open('pravila', { 'GET /blending/settings': () => ({ id: 0, version: 0, separateApprover: false, previousCargoCheck: false, lineShareTolerance: null, additiveTolerancePercent: null }), 'GET /blending/formulas': () => [], 'GET /blending/rules': () => [], 'GET /blending/compatibility': () => [], 'POST /blending/compatibility': () => ({ id: 1 }) })
    const user = userEvent.setup()
    expect(await screen.findByLabelText('Pre utovara proveri prethodni teret komore')).not.toBeChecked()
    await user.click(screen.getByRole('button', { name: 'Dodaj par' }))
    const dialog = await screen.findByRole('dialog')
    await user.selectOptions(within(dialog).getByLabelText('Prethodna roba *'), '5')
    await user.selectOptions(within(dialog).getByLabelText('Nova roba *'), '6')
    await user.type(within(dialog).getByLabelText('Koraci čišćenja, odvojeni tačkom i zarezom'), 'Pranje; Pregled')
    await user.click(within(dialog).getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ previousMaterialId: 5, nextMaterialId: 6, verdict: 'AfterCleaning', steps: ['Pranje', 'Pregled'] }))
  })
})
