import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { PlanPage } from './PlanPage'

const day = (n: number, extra: object = {}) => ({ day: `2026-03-${10 + n}`, expected: 1000, low: 800, high: 1300, known: 0, inL: 0, outL: 1000, closeL: 5000 - n * 1000, highDemandCloseL: 4000, ...extra })
const goods = (extra: object = {}) => ({ materialId: 1, name: 'Dizel', stockL: 5000, notReleasedL: 0, capacityL: 9000, safetyL: 2000, undatedInL: 0, leadDays: 2, basis: 'Weekly', historyDays: 90, dailyL: 1000, trendPercent: 0, checks: 40, days: [day(0), day(1), day(2)], lowUtc: '2026-03-13T08:00:00Z', outUtc: '2026-03-14T08:00:00Z', earliestOutUtc: null, order: { needDay: '2026-03-13', latestDay: '2026-03-11', late: false, quantityL: 4000, reasons: ['Zaliha pada.'] }, nextArrival: null, explanation: ['Prosek je 1000 L.'], ...extra })
const issue = (key: string, text: string) => ({ key, kind: 'NoRoom', atUtc: '2026-03-11T08:00:00Z', untilUtc: null, text, advice: 'Sačekajte.', route: '/pristan', quantityL: 10, materialId: 1, moves: ['v1:1'], visits: [] })
const plan = { nowUtc: '2026-03-10T08:00:00Z', days: ['2026-03-10', '2026-03-11', '2026-03-12'], goods: [goods(), goods({ materialId: 2, name: 'Benzin', basis: 'None', lowUtc: null, outUtc: null, order: null, explanation: ['Istorije nema dovoljno.'] })], tanks: [{ tankId: 4, name: 'T1', materialId: 1, capacityL: 10000, inService: true, active: true, closeL: [5000, 4000, 3000] }], moves: [{ key: 'v1:1', source: 'Vessel', sourceId: 1, label: 'Brod Aurora', lane: 'Vez 1', direction: 'Receipt', materialId: 1, quantityL: 9000, startUtc: '2026-03-11T08:00:00Z', endUtc: '2026-03-11T20:00:00Z', route: '/pristan', tanks: [], conflict: true }], slots: [], load: [{ day: '2026-03-10', vehicles: 4, capacity: 10 }], issues: [issue('a', 'Brod Aurora: nema mesta.')], closures: [{ key: 'd1:Tank4', kind: 'Permit', place: 'T1', label: 'Dozvola DR-1', fromUtc: '2026-03-10T10:00:00Z', toUtc: '2026-03-10T14:00:00Z', route: '/dozvole-za-rad', conflict: false }] }
const task = (extra: object = {}) => ({ key: 'transfer:1', kind: 'Transfer', status: 'Open', dueUtc: '2026-03-10T12:00:00Z', text: 'Prepumpajte 1000 L.', reason: 'T1 ostaje prazan.', saving: 'Utovar ne staje.', route: '/zalihe', decidedBy: null, decidedUtc: null, note: null, result: null, ...extra })

function open(path: string, extra: Record<string, (call: Call) => unknown> = {}, permissions: string[] = ['planning.manage']) {
  const calls = serve({ 'GET /terminal': () => ({ timeZone: 'Etc/UTC' }), 'GET /planning/board': () => ({ computedUtc: plan.nowUtc, error: null, plan, arms: [{ id: 7, name: 'R1' }], bays: [{ id: 3, name: 'A1' }] }), ...extra })
  openScreen(<Route path="plan" element={<PlanPage />} />, { path, permissions, lookups: { tanks: [{ id: 4, name: 'T1', materialId: 1 }], materials: [{ id: 1, name: 'Dizel' }] } })
  return calls
}

describe('ekran Plan i prognoza', () => {
  it('roba: kaže kada nestaje i kako je prognoza nastala, i kada istorije nema dovoljno', async () => {
    open('/plan', {}, [])
    expect(await screen.findByText('Prosek je 1000 L.')).toBeInTheDocument()
    expect(screen.getByText('istorije nema dovoljno')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Ponovo izračunaj' })).toBeNull()
    await userEvent.setup().click(screen.getByRole('button', { name: 'Benzin' }))
    expect(screen.getByText('Istorije nema dovoljno.')).toBeInTheDocument()
  })

  it('vremenska linija: sudar je označen i znakom, ne samo bojom', async () => {
    open('/plan?strana=linija')
    expect(await screen.findByRole('link', { name: '! ↓ Brod Aurora' })).toBeInTheDocument()
    expect(screen.getByText('Brod Aurora: nema mesta.')).toBeInTheDocument()
    expect(screen.getByText('T1, zatvoreno')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Dozvola DR-1' })).toHaveAttribute('href', '/dozvole-za-rad')
  })

  it('plan dana: prihvatanje traži potvrdu i šalje verziju; bez prava na radnju dugmeta nema', async () => {
    const view = { version: 6, day: '2026-03-10', computedUtc: plan.nowUtc, tasks: [{ task: task(), permission: 'receipts.operate' }] }
    const calls = open('/plan?strana=dan', { 'GET /planning/day': () => view, 'POST /planning/day/accept': () => view }, ['planning.manage', 'receipts.operate'])
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Prihvati' }))
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
    const buttons = await screen.findByRole('dialog')
    await user.click([...buttons.querySelectorAll('button')].at(-1)!)
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ version: 6, key: 'transfer:1', note: null }))
  })
  it('plan dana: bez prava na radnju ostaje samo odbijanje', async () => {
    open('/plan?strana=dan', { 'GET /planning/day': () => ({ version: 1, day: '2026-03-10', computedUtc: plan.nowUtc, tasks: [{ task: task(), permission: 'receipts.operate' }] }) })
    expect(await screen.findByRole('button', { name: 'Odbij' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Prihvati' })).toBeNull()
  })

  it('šta ako: šalje pretpostavke i pokazuje razliku', async () => {
    const calls = open('/plan?strana=sta-ako', { 'POST /planning/what-if': () => ({ difference: { goods: [], added: [issue('b', 'Nov sudar na vezu.')], removed: [], peakLoadBefore: 40, peakLoadAfter: 60 }, plan }) })
    const user = userEvent.setup()
    await user.selectOptions(await screen.findByLabelText('Brod, serija, kompozicija ili mešanje'), 'Vessel:1')
    const hours = screen.getByLabelText('Kasni, sati (minus: dolazi ranije)')
    await user.clear(hours)
    await user.type(hours, '12')
    await user.click(screen.getByRole('button', { name: 'Izračunaj' }))
    expect(await screen.findByText('Nov sudar na vezu.')).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ delays: [{ source: 'Vessel', sourceId: 1, hours: 12 }], tanksOut: [], armsOut: [], baysOut: [], demandPercent: 0 })
  })

  it('tačnost i podešavanja: greška po robi, a rok isporuke se čuva', async () => {
    const calls = open('/plan?strana=tacnost', {
      'GET /planning/accuracy': () => ({ goods: [{ materialId: 1, name: 'Dizel', daysAhead: 1, count: 20, trials: 18, averageErrorL: 120, errorPercent: 12, biasPercent: 6, inRangePercent: 80 }], days: { 1: [{ day: '2026-03-09', actualL: 1000, expectedL: 1100, lowL: 900, highL: 1300, trial: true }] } }),
      'GET /planning/settings': () => ({ settings: { id: 1, version: 2, horizonDays: 21 }, rules: [] }),
      'PUT /planning/rules': () => ({}),
    })
    const user = userEvent.setup()
    expect(await screen.findByText('proba unazad: 18')).toBeInTheDocument()
    expect(screen.getByText('prognoza je veća od stvarne')).toBeInTheDocument()
    await user.click(screen.getByRole('tab', { name: 'Podešavanja plana' }))
    await user.click(await screen.findByRole('button', { name: 'Izmeni' }))
    const dialog = within(await screen.findByRole('dialog'))
    await user.type(dialog.getByLabelText('Rok isporuke, dana'), '7')
    await user.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ materialId: 1, leadDays: 7, version: 0 }))
  })
})
