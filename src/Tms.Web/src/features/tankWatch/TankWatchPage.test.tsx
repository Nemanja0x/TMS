import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { NOTICE } from '../../lib/outbound'
import { TankWatchPage } from './TankWatchPage'

const alarm = (extra: object = {}) => ({ id: 7, tankId: 1, tank: 'T1', kind: 'UnexpectedMove', priority: 'High', text: 'Rezervoar T1: promena -1200 L bez otvorene operacije (prag 1000 L).', raisedUtc: '2026-03-10T08:00:00Z', clearedUtc: null, ackUtc: null, ackBy: null, ackNote: null, shelvedUntilUtc: null, shelvedBy: null, shelveReason: null, repeats: 0, ...extra })
const event = { key: 'a7', title: 'Rezervoar T1 opada.', priority: 'High', sinceUtc: '2026-03-10T08:00:00Z', waiting: true, shelved: false, cause: 'Sumnja na curenje.', evidence: ['Nema otvorenog utovara.'], checks: ['Pregledajte rezervoar.'], alarms: [alarm(), alarm({ id: 8, kind: 'Critical', text: 'Rezervoar T1: kritično.' })] }
const tank = (extra: object = {}) => ({ tankId: 1, tank: 'T1', material: 'ED', capacityL: 5000000, volumeL: 1000000, levelMm: 2400, temperatureC: 15, measuredUtc: '2026-03-10T08:00:00Z', unknown: null, flowLph: 60000, flowUnknown: null, nextKind: 'High', nextLimitL: 1060000, hoursToNext: 1, hoursToFull: 66.67, hoursToEmpty: null, hasLimits: true, worst: 'High', operations: [], ...extra })
const lost = tank({ tankId: 2, tank: 'T2', volumeL: null, temperatureC: null, unknown: 'Merenje nije dostupno.', flowLph: null, nextKind: null, nextLimitL: null, hoursToNext: null, hoursToFull: null, hasLimits: false, worst: null })
const fit = { tankId: 1, tank: 'T1', operation: 'pretovar cevovodom C-1', whenUtc: null, amountL: 200000, freeL: 60000, overL: 140000, together: false, running: false, fromBooks: false }
const view = { readUtc: '2026-03-10T08:00:00Z', simulated: true, newAlarms: 2, flood: false, events: [event], tanks: [tank(), lost], fits: [fit, { ...fit, operation: 'staje', overL: 0 }] }

function open(path: string, extra: Record<string, (call: Call) => unknown> = {}, permissions = ['tankwatch.operate', 'tankwatch.manage']) {
  const calls = serve({ 'GET /terminal': () => ({ timeZone: 'Etc/UTC' }), 'GET /tank-watch': () => view, ...extra })
  openScreen(<Route path="nadzor" element={<TankWatchPage />} />, { path, permissions, lookups: { tanks: [{ id: 1, name: 'T1', materialId: 1, capacityL: 5000000 }], materials: [{ id: 1, name: 'ED' }] } })
  return calls
}

describe('ekran Nadzor rezervoara', () => {
  it('prvo pokazuje događaj sa uzrokom i proverom, vreme do granice i „ne zna se“ bez merenja', async () => {
    open('/nadzor', {}, [])
    expect(await screen.findByText('Sumnja na curenje.')).toBeInTheDocument()
    expect(screen.getByText(/Pregledajte rezervoar/)).toBeInTheDocument()
    expect(screen.getByText('60 min')).toBeInTheDocument()
    expect(screen.getByText('Merenje nije dostupno.')).toBeInTheDocument()
    expect(screen.getAllByText('ne zna se').length).toBeGreaterThanOrEqual(3)
    expect(screen.getByText('pretovar cevovodom C-1')).toBeInTheDocument()
    expect(screen.queryByText('staje')).toBeNull()
    expect(screen.getByText('simulacija')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Potvrdi' })).toBeNull()
  })

  it('potvrda ide za ceo događaj sa napomenom, a utišavanje nosi razlog i ne nudi se za kritičan', async () => {
    const calls = open('/nadzor', { 'POST /tank-watch/alarms/ack': () => ({ acknowledged: 2 }), 'POST /tank-watch/alarms/7/shelve': () => alarm() })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    const prompt = await screen.findByRole('dialog')
    await user.type(within(prompt).getByRole('textbox'), 'Ekipa je poslata')
    await user.keyboard('{Enter}')
    await waitFor(() => expect(calls.find((c) => c.path === '/tank-watch/alarms/ack')?.body).toEqual({ ids: [7, 8], note: 'Ekipa je poslata' }))
    await user.click(screen.getByText('Dokazi i alarmi (2)'))
    const silence = await screen.findAllByRole('button', { name: 'Utišaj' })
    expect(silence).toHaveLength(1)
    await user.click(silence[0])
    await user.type(await screen.findByLabelText('Razlog *'), 'Radovi')
    await user.click(screen.getByRole('button', { name: 'Utišaj alarm' }))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/shelve'))?.body).toEqual({ minutes: 60, reason: 'Radovi' }))
  })

  it('granice: prazno polje ostaje prazno, a izmena nosi verziju', async () => {
    const limits = { id: 3, version: 4, tankId: 1, lowLowL: null, lowL: 100, highL: 900, highHighL: null, criticalL: null, criticalLevelMm: null, tempMinC: null, tempMaxC: null, maxRiseLph: null, maxFallLph: null, hysteresisL: 5, delaySeconds: 30, idleThresholdL: null, active: true, note: null }
    const calls = open('/nadzor?strana=granice', { 'GET /tank-watch/limits': () => [limits], 'PUT /tank-watch/limits/1': () => limits })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Izmeni' }))
    const high = await screen.findByLabelText('Visok, L')
    await user.clear(high)
    await user.type(high, '950')
    await user.click(screen.getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ version: 4, lowL: 100, highL: 950, highHighL: null }))
  })

  it('probe i istorija se otvaraju, a alarm rezervoara može da se izabere u obaveštenjima', async () => {
    open('/nadzor?strana=probe', { 'GET /tank-watch/tests': () => ({ tanks: [{ tankId: 1, tank: 'T1', last: { id: 1, tankId: 1, doneOn: '2025-03-01', doneBy: 'Služba', result: 'Passed', nextDue: '2026-03-01', device: null, note: null }, state: 'Overdue', daysLeft: -9 }], tests: [] }) })
    expect(await screen.findByText('rok je prošao')).toBeInTheDocument()
    expect(screen.getByText('kasni 9 dana')).toBeInTheDocument()
    expect((NOTICE as Record<string, string>).TankAlarm).toBe('Alarm rezervoara')
  })
})
