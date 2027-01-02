import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { Route } from 'react-router'
import { api } from '../../api/client'
import { openScreen, serve } from '../../test/host'
import { ProposalCard } from '../../pages/assistant/ProposalCard'
import type { AiProposal } from '../../api/types'
import { onboarding } from './index'
import { trainingLink } from './session'
import { TrainingBar } from './TrainingBar'

afterEach(() => {
  window.sessionStorage.clear()
  vi.restoreAllMocks()
})
const routes = onboarding.routes.map((r) => <Route key={r.path} path={r.path} element={r.element} />)

describe('Postavljanje', () => {
  it('pokazuje šta nedostaje i zašto je važno, a preskače samo ono što sme, uz razlog', async () => {
    const step = { key: 'arms', title: 'Ostrva i ruke', why: 'Ruka povezuje računar protoka i rezervoar.', route: '/maticni', state: 'Partial', facts: ['Ostrva: 1, ruku: 1'], skipped: [], issues: [{ key: 'arm:1', text: 'Ruka R1 nema rezervoar za FAME.', route: '/maticni', blocks: true, maySkip: false }, { key: 'port:RailScale', text: 'Železnička vaga je u simulaciji.', route: '/uredjaji', blocks: false, maySkip: true }] }
    const calls = serve({ 'GET /setup': () => ({ steps: [{ ...step, key: 'terminal', title: 'Terminal', state: 'Done', issues: [] }, step], done: 1, next: 'arms' }), 'POST /setup/skips': () => ({}) })
    openScreen(routes, { path: '/postavljanje' })
    const card = await screen.findByRole('region', { name: 'Ostrva i ruke' })
    expect(screen.getByText('Urađeno 1 od 2 koraka')).toBeTruthy()
    expect(within(card).getByText('sledeće')).toBeTruthy()
    expect(within(card).getByText('zaustavlja rad')).toBeTruthy()
    expect(within(card).getAllByRole('button')).toHaveLength(1)
    fireEvent.click(within(card).getByRole('button', { name: /Ne koristi se ovde/ }))
    const field = await screen.findByLabelText('Zašto se ovo na vašem terminalu ne koristi?')
    fireEvent.change(field, { target: { value: 'Nema železnice' } })
    fireEvent.submit(field)
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ key: 'port:RailScale', reason: 'Nema železnice' }))
  })
  it('uslov koji podaci pobijaju nema dugme za potvrdu', async () => {
    const item = { why: '', automatic: true, holds: false, evidence: 'Neobjašnjenih razlika: 3.', confirmed: false, by: null, atUtc: null, note: null, id: 0, version: 0, own: false }
    serve({ 'GET /setup/cutover': () => ({ ready: false, items: [{ ...item, key: 'compare', title: 'Bez razlika' }, { ...item, key: 'backup', title: 'Kopija', automatic: false, holds: null, evidence: null }] }) })
    openScreen(routes, { path: '/postavljanje/prelazak' })
    expect(await screen.findByText('Neobjašnjenih razlika: 3.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Potvrdi: Bez razlika' })).toBeNull()
    expect(screen.getByRole('button', { name: 'Potvrdi: Kopija' })).toBeTruthy()
  })
  it('pročitan spisak se pre upisa ispravlja u tabeli', async () => {
    const calls = serve({ 'POST /assistant/proposals/5/accept': () => ({}) })
    const proposal = { id: 5, kind: 'SetupImport', status: 'Open', title: 'Rezervoari', reason: '', payload: { kind: 'tanks', columns: ['Naziv', 'Roba'], rows: [['T1', 'Dizl'], ['', '']] }, findings: [], byRules: false, mayAccept: true, createdUtc: '2026-03-10T08:00:00Z' } as unknown as AiProposal
    openScreen(<Route path="/" element={<ProposalCard proposal={proposal} />} />, { path: '/' })
    fireEvent.change(screen.getByLabelText('Roba, red 1'), { target: { value: 'Dizel' } })
    fireEvent.click(screen.getByRole('button', { name: 'Izbaci red 2' }))
    fireEvent.click(screen.getByRole('button', { name: 'Prihvati i upiši' }))
    await waitFor(() => expect(calls[0]?.body).toEqual({ payload: { kind: 'tanks', columns: ['Naziv', 'Roba'], rows: [['T1', 'Dizel']] } }))
  })
})

describe('Obuka', () => {
  const exercise = { key: 'regular', title: 'Redovan utovar', about: 'Ceo put.', minutes: 10, steps: 6, bestScore: null, passed: false, passedUtc: null }
  it('na servisu sa pravom opremom vežba ne može da se počne', async () => {
    serve({ 'GET /training': () => ({ refusal: 'Vežbe rade samo u simulaciji.', exercises: [exercise], runningId: null, runs: [] }) })
    openScreen(routes, { path: '/obuka' })
    expect(await screen.findByText('Vežbe rade samo u simulaciji.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: /Počni/ })).toBeNull()
  })
  it('dok vežba traje svaki zahtev nosi njen broj, a traka pokazuje sledeći korak i pomoć na zahtev', async () => {
    window.sessionStorage.setItem('tms-training', '12')
    const step = { key: 'queue', text: 'Nalog je u redu.', hint: null, route: '/nalozi', guide: 'red', done: false, hintUsed: false }
    const calls = serve({ 'GET /training/12/current': () => ({ runId: 12, exercise: 'regular', title: 'Redovan utovar', task: 'Otpremite nalog U-1.', steps: [step, { ...step, key: 'bay', text: 'Vozilo je na ostrvu.' }], mistakes: [], score: 0, complete: false, shipmentId: 3 }), 'POST /training/12/hint': () => ({}), 'GET /orders': () => [] })
    openScreen(<Route path="/" element={<TrainingBar />} />, { path: '/' })
    expect(await screen.findByText('Nalog je u redu.')).toBeTruthy()
    expect(screen.getByText('VEŽBA')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /Pomoć/ }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ step: 'queue' }))
    await api('GET', '/orders')
    expect((vi.mocked(fetch).mock.calls.at(-1)![1]!.headers as Record<string, string>)['X-Tms-Training']).toBe('12')
    window.sessionStorage.clear()
    await api('GET', '/orders')
    expect((vi.mocked(fetch).mock.calls.at(-1)![1]!.headers as Record<string, string>)['X-Tms-Training']).toBeUndefined()
  })
  it('broj vežbe se dodaje samo vezama ka servisu', () => {
    expect(trainingLink('/api/documents/1/pdf', 4)).toBe('/api/documents/1/pdf?training=4')
    expect(trainingLink('/api/x?a=1', 4)).toBe('/api/x?a=1&training=4')
    expect(trainingLink('/nalozi', 4)).toBe('/nalozi')
    expect(trainingLink('/api/x?training=4', 4)).toBe('/api/x?training=4')
  })
})

describe('Uputstva', () => {
  it('strana se otvara iz veze, sa koracima i vezom na ekran', async () => {
    serve({ 'GET /guides': () => [{ id: 'red', role: 'operater', route: '/nalozi', title: 'Stavite nalog u red', when: 'Kada kiosk ne radi.', steps: ['Otvorite nalog.', 'Dodajte ga u red.'], watch: 'Pročitajte razloge.' }] })
    openScreen(routes, { path: '/uputstva?strana=red' })
    expect(await screen.findByRole('heading', { name: 'Stavite nalog u red' })).toBeTruthy()
    expect(screen.getAllByRole('listitem')).toHaveLength(2)
    expect(screen.getByRole('link', { name: 'Otvori ekran' }).getAttribute('href')).toBe('/nalozi')
  })
})
