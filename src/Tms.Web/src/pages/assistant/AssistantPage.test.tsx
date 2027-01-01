import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { AssistantPage } from './AssistantPage'

const task = (extra: object = {}) => ({ id: 7, kind: 'Question', status: 'Done', text: 'stanje', parentId: null, subjectId: null, companyId: null, fileName: null, createdUtc: '2026-03-10T08:00:00Z', answer: 'U T1 ima 1.000 L.', error: null, byRules: false, warnings: [], sources: [], ...extra })
const proposal = (extra: object = {}) => ({ id: 3, taskId: 7, kind: 'Order', status: 'Open', title: 'Prodajna porudžbina', reason: 'Pročitano: Jug', payload: { type: 'Sales', partnerId: 0, productId: 1, quantity: 5000, uom: 'L15', status: 'Created' }, findings: ["'Jug' nije nađeno."], byRules: false, edited: false, hasFile: false, mayAccept: true, createdUtc: '2026-03-10T08:00:00Z', ...extra })
const state = { ready: true, reason: null, model: 'probni', tokensToday: 0, dailyLimit: 100 }

function open(path: string, extra: Record<string, (call: Call) => unknown> = {}) {
  const calls = serve({ 'GET /assistant/state': () => state, 'GET /attention': () => [], 'GET /assistant/tasks?kind=Question&take=50': () => [], ...extra })
  openScreen(<Route path="pomocnik" element={<AssistantPage />} />, { path, permissions: ['assistant.use'], lookups: { companies: [{ id: 4, name: 'Jug Petrol' }], products: [{ id: 1, name: 'Dizel' }] } })
  return calls
}

describe('ekran Pomoćnik', () => {
  it('čeka odgovor iz pozadine i uz njega pokazuje podatke i upozorenje, a sledeće pitanje nastavlja razgovor', async () => {
    let asked = 0
    const calls = open('/pomocnik', {
      'POST /assistant/tasks': () => task({ status: 'Queued', answer: null }),
      'GET /assistant/tasks/7': () => (asked++ === 0 ? task({ status: 'Running', answer: null }) : task({ warnings: ['Brojevi kojih nema u podacima: 5.'], sources: [{ title: 'Rezervoari', route: '/zalihe', head: ['Rezervoar'], rows: [['T1']], note: null }] })),
      'GET /assistant/proposals?taskId=7': () => [],
    })
    const user = userEvent.setup()
    await user.type(await screen.findByLabelText(/Pitajte svojim rečima/), 'stanje{Enter}')
    expect(await screen.findByText(/Pomoćnik radi/)).toBeInTheDocument()
    expect(await screen.findByText('U T1 ima 1.000 L.', {}, { timeout: 4000 })).toBeInTheDocument()
    expect(screen.getByText('Rezervoari (1)')).toBeInTheDocument()
    expect(screen.getByText(/Brojevi kojih nema/)).toBeInTheDocument()
    await user.type(screen.getByLabelText(/Nastavite razgovor/), 'a T2?{Enter}')
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST').at(-1)?.body).toMatchObject({ kind: 'Question', text: 'a T2?', parentId: 7 }))
  })

  it('predlog se ispravlja u formi i šalje ceo; bez prava nema dugmeta za prihvatanje', async () => {
    const calls = open('/pomocnik?strana=predlozi', {
      'GET /assistant/proposals?status=Open': () => [proposal(), proposal({ id: 4, title: 'Tuđa radnja', mayAccept: false })],
      'POST /assistant/proposals/3/accept': () => proposal({ status: 'Accepted' }),
    })
    const user = userEvent.setup()
    const card = await screen.findByRole('region', { name: 'Prodajna porudžbina' })
    await user.selectOptions(within(card).getByLabelText('Partner *'), '4')
    await user.click(within(card).getByRole('button', { name: 'Proveri i prihvati' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ payload: { type: 'Sales', partnerId: 4, productId: 1, quantity: 5000, uom: 'L15' } }))
    expect(within(screen.getByRole('region', { name: 'Tuđa radnja' })).queryByRole('button', { name: 'Proveri i prihvati' })).toBeNull()
  })

  it('bez modela kaže zašto i ne nudi čitanje fajla', async () => {
    open('/pomocnik?strana=papiri', { 'GET /assistant/state': () => ({ ...state, ready: false, reason: 'AI model nije podešen.' }) })
    expect(await screen.findByText(/AI model nije podešen/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Dodaj fajl/ })).toBeDisabled()
  })
})
