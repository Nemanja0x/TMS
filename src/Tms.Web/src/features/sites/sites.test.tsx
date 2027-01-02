import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { Route } from 'react-router'
import { AuthProvider } from '../../auth/AuthProvider'
import { useAuth } from '../../auth/context'
import { LoginPage } from '../../auth/LoginPage'
import { openScreen, serve } from '../../test/host'
import { fmt } from '../../lib/format'
import { ApprovalsPage } from './ApprovalsPage'
import { readable } from './fields'
import { SecondFactorPage } from './SecondFactor'
import { SecurityPage } from './SecurityPage'
import { SitesPage } from './SitesPage'

afterEach(() => vi.restoreAllMocks())

const site = (code: string, name: string, online = true) => ({
  site: { code, name, lastSeenUtc: '2026-03-10T08:00:00Z', openShipments: 1, inQueue: 2, loadsToday: 3, loadedTodayL15: 90000, tanks: [] },
  online,
  minutesAgo: 2,
  report: { demo: false, problemsNow: online ? 0 : 1, problemsToday: 0, problems: online ? [] : ['Merenje kasni.'], waitMinutes: 12, lossL: -50, unmeasuredDays: 0, goods: [{ code: 'D10', name: 'Dizel', availableL15: 1000 }] },
  shipped7: 500000,
  received7: 0,
  waitingOrders: 0,
  refusedOrders: 0,
})
const view = { sites: [site('A', 'Jug'), site('B', 'Sever', false)], rules: { id: 0, version: 0, lateMinutes: 15, maxQueue: 10 }, suggestions: 1 }
const orders = {
  orders: [],
  reroutes: [],
  suggestions: [{ orderId: 5, shipmentNumber: 'N-1', from: 'A', fromName: 'Jug', status: 'Waiting', reasons: ['Nema robe.'], options: [{ code: 'B', name: 'Sever', inQueue: 1, waitMinutes: 5 }], needsCancel: true }],
}

describe('terminali', () => {
  it('prikazuje stanje svakog terminala, a naloge samo uz pravo', async () => {
    serve({ 'GET /sites': () => view })
    openScreen(<Route path="terminali" element={<SitesPage />} />, { path: '/terminali' })
    expect(await screen.findByText('Jug')).toBeInTheDocument()
    expect(screen.getByText('ne javlja se')).toBeInTheDocument()
    expect(screen.getByText('Merenje kasni.')).toBeInTheDocument()
    expect(screen.queryByRole('tab', { name: 'Nalozi' })).toBeNull()
  })
  it('preusmerava tek posle potvrde', async () => {
    const user = userEvent.setup()
    const calls = serve({ 'GET /sites': () => view, 'GET /sites/orders': () => orders, 'POST /sites/orders/5/reroute': () => ({}) })
    openScreen(<Route path="terminali/:deo" element={<SitesPage />} />, { path: '/terminali/nalozi', permissions: ['sites.manage'] })
    await user.click(await screen.findByRole('button', { name: /Preusmeri na Sever/ }))
    expect(await screen.findByText(/Prvo se poništava na starom/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Otkaži' }))
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
    await user.click(screen.getByRole('button', { name: /Preusmeri na Sever/ }))
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ toSite: 'B' }))
  })
})

describe('odobrenja', () => {
  const row = { kind: 'access', changes: [{ field: 'role', old: 'Pregled', new: 'Administrator' }], proposedBy: 'Ana', createdUtc: '2026-03-10T08:00:00Z', expiresUtc: '2026-03-13T08:00:00Z', status: 'Waiting', decidedBy: null, decidedUtc: null, reason: null }
  it('svoj predlog može samo da se povuče, a tuđ da se odobri', async () => {
    serve({ 'GET /approvals': () => [{ ...row, id: 1, title: 'Korisnik ana', mine: true, canDecide: false }, { ...row, id: 2, title: 'Uloga Pregled', mine: false, canDecide: true }] })
    openScreen(<Route path="odobrenja" element={<ApprovalsPage />} />, { path: '/odobrenja' })
    const mine = within(await screen.findByRole('region', { name: 'Korisnik ana' }))
    expect(mine.queryByRole('button', { name: 'Odobri' })).toBeNull()
    expect(mine.getByRole('button', { name: 'Povuci' })).toBeInTheDocument()
    expect(within(screen.getByRole('region', { name: 'Uloga Pregled' })).getByRole('button', { name: 'Odobri' })).toBeInTheDocument()
  })
})

describe('odobrenja granica i pravila mešanja', () => {
  it('polja i vrednosti imaju nazive sa ekrana, a ne oznake iz programa', () => {
    expect(readable('tanks', { field: 'highL', old: '4300000', new: '4295000' })).toEqual({ field: 'Visok, L', old: fmt(4300000), new: fmt(4295000) })
    expect(readable('blending', { field: 'parts[2].maxPercent', old: '7', new: '10' })).toEqual({ field: 'Sastojci 2, Najviše, %', old: '7', new: '10' })
    expect(readable('blending', { field: 'verdict', old: null, new: 'Forbidden' }).new).toBe('zabranjeno')
    expect(readable('blending', { field: 'parts', old: null, new: '1) materialId=FAME, maxPercent=7' }).new).toBe('1) Roba: FAME, Najviše, %: 7')
    expect(readable('access', { field: 'role', old: 'A', new: 'B' })).toEqual({ field: 'role', old: 'A', new: 'B' })
  })
})

describe('bezbednost', () => {
  it('uz nalaz stoji šta da se uradi', async () => {
    serve({ 'GET /security': () => ({ atUtc: '', users: 3, withSecondFactor: 1, companySignIn: false, chain: { ok: true }, findings: [{ code: 'x', level: 'High', text: 'Kratak ključ.', advice: 'Zamenite ga.', route: null, items: ['vaga'] }] }) })
    openScreen(<Route path="bezbednost" element={<SecurityPage />} />, { path: '/bezbednost', permissions: ['security.manage'] })
    expect(await screen.findByText('Kratak ključ.')).toBeInTheDocument()
    expect(screen.getByText('Zamenite ga.')).toBeInTheDocument()
    expect(screen.getByText('vaga')).toBeInTheDocument()
  })
})

describe('druga potvrda', () => {
  function Gate() {
    const { state } = useAuth()
    return state.status === 'secondFactor' ? <SecondFactorPage needs={state.needs} /> : state.status === 'ready' ? <p>Ušao</p> : state.status === 'anonymous' ? <LoginPage /> : null
  }
  const open = () => render(<MantineProvider><QueryClientProvider client={new QueryClient()}><AuthProvider><Gate /></AuthProvider></QueryClientProvider></MantineProvider>)
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status })

  it('posle lozinke traži kod; pogrešan ostaje na istoj strani, ispravan pušta dalje', async () => {
    let stage = 'out'
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input).replace('/api', '')
      if (path === '/system') return json({ name: 'TMS', ports: {} })
      if (path === '/auth/login') return ((stage = 'code'), json({ secondFactor: 'Code' }))
      if (path === '/auth/second-factor') return json({ needs: 'Code', active: true })
      if (path === '/auth/second-factor/verify') return JSON.parse(String(init?.body)).code === '123456' ? ((stage = 'in'), new Response(null, { status: 204 })) : json({ error: 'Kod nije ispravan ili je već iskorišćen.', details: [] }, 403)
      if (path === '/auth/me') return stage === 'in' ? json({ id: 1, permissions: [] }) : stage === 'code' ? json({ error: 'Prijava čeka drugu potvrdu.', details: ['SECOND_FACTOR_REQUIRED'] }, 403) : json({ error: 'Potrebna je prijava.' }, 401)
      return json({ error: path }, 404)
    })
    const user = userEvent.setup()
    open()
    await user.type(await screen.findByLabelText('Korisničko ime'), 'ana')
    await user.type(screen.getByLabelText('Lozinka'), 'tajna')
    await user.click(screen.getByRole('button', { name: 'Prijava' }))
    const code = await screen.findByLabelText('Kod iz aplikacije')
    await user.type(code, '000000{Enter}')
    expect(await screen.findByText('Kod nije ispravan ili je već iskorišćen.')).toBeInTheDocument()
    await user.type(screen.getByLabelText('Kod iz aplikacije'), '123456{Enter}')
    expect(await screen.findByText('Ušao')).toBeInTheDocument()
  })
  it('obavezno podešavanje pokazuje ključ jednom i na kraju rezervne kodove', async () => {
    const calls = serve({ 'POST /auth/second-factor/setup': () => ({ secret: 'ABCDEFGH', uri: 'otpauth://totp/x' }), 'POST /auth/second-factor/enable': () => ({ codes: ['AAAA-BBBB-CCCC'] }) })
    const user = userEvent.setup()
    openScreen(<Route path="*" element={<SecondFactorPage needs="Setup" />} />, { path: '/' })
    await user.click(screen.getByRole('button', { name: 'Počni podešavanje' }))
    expect(await screen.findByText('ABCD EFGH')).toBeInTheDocument()
    await user.type(screen.getByLabelText('Kod iz aplikacije'), '123456{Enter}')
    expect(await screen.findByText('AAAA-BBBB-CCCC')).toBeInTheDocument()
    expect(screen.queryByText('ABCD EFGH')).toBeNull()
    expect(calls.at(-1)?.body).toEqual({ code: '123456' })
  })
  it('dugme za nalog firme postoji samo kada je podešeno', async () => {
    const answer = (companySignIn: string | null) => vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => (String(input).endsWith('/system') ? json({ name: 'TMS', ports: {}, companySignIn }) : json({ error: 'Potrebna je prijava.' }, 401)))
    answer(null)
    const first = open()
    await screen.findByLabelText('Korisničko ime')
    expect(screen.queryByRole('link')).toBeNull()
    first.unmount()
    answer('')
    open()
    expect(await screen.findByRole('link', { name: 'Prijava nalogom firme' })).toHaveAttribute('href', '/signin/company')
  })
})
