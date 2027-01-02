import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { MaintenancePage } from './MaintenancePage'
import { PermitsPage } from './PermitsPage'

const lookups = { bays: [{ id: 2, name: 'A2' }], arms: [{ id: 3, name: 'A2-3', bayId: 2 }], tanks: [{ id: 3, name: 'T3' }] }
const order = (extra: object = {}) => ({ id: 7, version: 4, number: 'RN-000007', kind: 'Fault', status: 'InProgress', assetId: 1, title: 'Curi spojnica', description: null, reportedBy: 'Olga', reportedUtc: '2026-03-10T08:00:00Z', assignedTo: null, dueOn: null, startedUtc: null, closedUtc: null, closedBy: null, outOfService: true, waitingFor: null, finding: null, otherCost: 0, checks: [], entries: [], parts: [], ...extra })
const orderView = (extra: object = {}) => ({ order: order(extra), assetName: 'A2-3', cost: 0, late: false, places: ['A2-3'], hours: 0, evidence: [] })
const signal = { key: 'flow:3', kind: 'Flow', assetName: 'A2-3', title: 'A2-3: protok je pao za 20 %', evidence: ['Poslednjih 8 točenja: 800 L/min'], advice: 'Pregledajte filter.' }
const overview = (signals: object[] = []) => ({ signals, openOrders: 1, outOfService: 1, overdueInspections: 2, dueSoon: 0, lowParts: 0 })
const arm = { kind: 'Arm', assetId: null, targetId: 3, name: 'A2-3', within: 'A2' }
const tank = { kind: 'Tank', assetId: 9, targetId: 3, name: 'T3', within: null }

function maintenance(extra: Record<string, (call: Call) => unknown> = {}, permissions = ['maintenance.manage']) {
  const calls = serve({ 'GET /maintenance/overview': () => overview(), 'GET /maintenance/orders?open=true': () => [orderView()], 'GET /maintenance/choices': () => [arm, tank], 'GET /maintenance/parts': () => [], 'GET /attachments?entityType=WorkOrder&entityId=7': () => [], ...extra })
  openScreen(<Route path="odrzavanje" element={<MaintenancePage />} />, { path: '/odrzavanje', permissions, lookups })
  return calls
}

describe('ekran Održavanje', () => {
  it('pokazuje šta je van rada i dokaz uz upozorenje; bez prava nema radnji', async () => {
    maintenance({ 'GET /maintenance/overview': () => overview([signal]) }, [])
    expect(await screen.findByText('Poslednjih 8 točenja: 800 L/min')).toBeInTheDocument()
    expect(screen.getByText('pregledi kasne: 2')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Prijavi kvar' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Nije važno' })).toBeNull()
  })

  it('rečenica popunjava prijavu, predlog modela se primenjuje ručno, a nalog otvara čovek', async () => {
    const reading = { asset: null, candidates: [arm], title: 'Ruka 3 curi', description: 'ruka 3 curi', suggestOutOfService: true, findings: ['Rečenica odgovara više komada opreme; izaberite pravi.'], byRules: true, jobId: 'j1', noModel: null }
    const calls = maintenance({
      'POST /maintenance/fault-text': () => reading,
      'GET /maintenance/fault-text/j1': () => ({ ...reading, asset: arm, candidates: [], title: 'Curi spojnica', findings: [], byRules: false, jobId: null }),
      'POST /maintenance/orders': () => ({ order: order(), warnings: ['Na mestu A2-3 točenje je u toku; ne prekida se, a novo nije moguće.'] }),
    })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Prijavi kvar' }))
    const dialog = within(await screen.findByRole('dialog'))
    await user.type(dialog.getByLabelText('Šta se desilo'), 'ruka 3 curi')
    await user.click(dialog.getByRole('button', { name: 'Popuni prijavu' }))
    expect(await dialog.findByText(reading.findings[0])).toBeInTheDocument()
    await waitFor(() => expect(dialog.getByLabelText('Naslov *')).toHaveValue('Ruka 3 curi'))
    await user.click(await dialog.findByRole('button', { name: 'Primeni' }))
    await waitFor(() => expect(dialog.getByLabelText('Naslov *')).toHaveValue('Curi spojnica'))
    expect(dialog.getByLabelText('Oprema je van rada dok se nalog ne zatvori')).not.toBeChecked()
    await user.click(dialog.getByLabelText('Oprema je van rada dok se nalog ne zatvori'))
    expect(calls.some((c) => c.path === '/maintenance/orders' && c.method === 'POST')).toBe(false)
    await user.click(dialog.getByRole('button', { name: 'Otvori nalog' }))
    await waitFor(() => expect(calls.find((c) => c.path === '/maintenance/orders' && c.method === 'POST')?.body).toMatchObject({ targetKind: 'Arm', targetId: 3, assetId: null, kind: 'Fault', title: 'Curi spojnica', outOfService: true }))
    expect(await screen.findByText(/točenje je u toku/)).toBeInTheDocument()
  }, 20000)

  it('zatvaranje naloga traži nalaz i šalje verziju', async () => {
    const calls = maintenance({ 'POST /maintenance/orders/7/close': () => order({ status: 'Closed' }) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'RN-000007' }))
    await user.click(await screen.findByRole('button', { name: 'Zatvori nalog' }))
    const field = await screen.findByLabelText('Nalaz: šta je nađeno i šta je urađeno')
    await user.type(field, 'Zamenjena zaptivka{Enter}')
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/close'))?.body).toEqual({ version: 4, note: 'Zamenjena zaptivka' }))
  }, 20000)
})

const permit = (extra: object = {}) => ({ id: 5, version: 2, number: 'DR-000005', typeId: 1, status: 'Requested', workOrderId: null, work: 'Zavarivanje', location: 'A2', places: [{ kind: 'Arm', placeId: 3 }], contractor: null, responsible: null, validFromUtc: '2026-03-10T08:00:00Z', validToUtc: '2026-03-10T16:00:00Z', requestedBy: 'Petra', approvedBy: null, conflictNote: null, note: null, measures: [{ text: 'Mesto pregledano', doneUtc: null, doneBy: null }], gas: [], isolations: [], events: [], ...extra })
const permitView = (extra: object = {}, more: object = {}) => ({ permit: permit(extra), typeName: 'Vrući radovi', kind: 'HotWork', places: ['A2-3'], areaClosed: false, expired: false, gasProblem: null, conflicts: [], running: [], mayApprove: true, orderNumber: null, gasLimits: [], ...more })
function permits(view: object, extra: Record<string, (call: Call) => unknown> = {}) {
  const calls = serve({ 'GET /work-permits?open=true': () => [view], ...extra })
  openScreen(<Route path="dozvole-za-rad" element={<PermitsPage />} />, { path: '/dozvole-za-rad', permissions: ['workpermits.request', 'workpermits.approve'], lookups })
  return calls
}

describe('ekran Dozvole za rad', () => {
  it('podnosilac ne dobija dugme za odobrenje', async () => {
    permits(permitView({}, { mayApprove: false }))
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'DR-000005' }))
    expect(await screen.findByText(/Odobrava drugo lice/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Odobri' })).toBeNull()
  })

  it('odobrenje uz sudar radova traži objašnjenje', async () => {
    const calls = permits(permitView({}, { conflicts: ['Dozvola DR-000004 na istom mestu: Farbanje'] }), { 'POST /work-permits/5/approve': () => permitView({ status: 'Approved' }) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'DR-000005' }))
    expect(await screen.findByText('Dozvola DR-000004 na istom mestu: Farbanje')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Odobri' }))
    await user.type(await screen.findByLabelText('Kako su radovi usklađeni?'), 'Naizmenično{Enter}')
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/approve'))?.body).toEqual({ version: 2, note: 'Naizmenično' }))
  }, 20000)

  it('merenje gasa i potvrda mere idu servisu, a dok rad traje mere se ne menjaju', async () => {
    const gasLimits = [{ gas: 'Primer', unit: '%', min: null, max: 5 }]
    const calls = permits(permitView({ status: 'Approved' }, { gasLimits, gasProblem: 'Nema merenja: Primer.' }), { 'POST /work-permits/5/gas': () => permitView(), 'POST /work-permits/5/measure': () => permitView() })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'DR-000005' }))
    expect(await screen.findByText('Nema merenja: Primer.')).toBeInTheDocument()
    await user.click(screen.getByLabelText('Mesto pregledano'))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/measure'))?.body).toEqual({ version: 2, index: 0, done: true }))
    await user.type(screen.getByLabelText('Instrument'), 'M-1')
    await user.type(screen.getByLabelText('Primer, %'), '1.5')
    await user.click(screen.getByRole('button', { name: 'Upiši merenje' }))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/gas'))?.body).toEqual({ version: 2, instrument: 'M-1', values: [{ gas: 'Primer', value: 1.5 }] }))
  }, 20000)
})
