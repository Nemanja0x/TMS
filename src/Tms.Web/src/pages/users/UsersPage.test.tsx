import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { UsersPage } from './UsersPage'

const permissions = [{ key: 'orders.edit', description: 'Izmena porudžbina' }, { key: 'queue.manage', description: 'Upravljanje redom čekanja' }, { key: 'users.manage', description: 'Korisnici i uloge' }]
const roles = [
  { id: 1, version: 3, name: 'Administrator', description: 'Sva prava', permissions: ['orders.edit', 'queue.manage', 'users.manage'] },
  { id: 2, version: 5, name: 'Dispečer', description: null, permissions: ['queue.manage'] },
  { id: 3, version: 1, name: 'Posmatrač', description: 'Samo gleda', permissions: [] },
]
const user = (id: number, username: string, extra: object = {}) => ({ id, version: 2, username, firstName: 'Milica', lastName: 'Jović', roleId: 2, role: 'Dispečer', active: true, lastLoginUtc: null, permissions: ['queue.manage'], mustChangePassword: false, passwordExpiresUtc: null, passwordNotice: null, ...extra })
const users = [user(1, 'admin', { roleId: 1, role: 'Administrator', passwordExpiresUtc: '2027-03-01T00:00:00Z' }), user(2, 'milica', { mustChangePassword: true }), user(3, 'stari', { active: false })]

function open(extra: Record<string, (call: Call) => unknown> = {}) {
  const calls = serve({ 'GET /users': () => users, 'GET /roles': () => roles, 'GET /permissions': () => permissions, ...extra })
  openScreen(<Route path="korisnici" element={<UsersPage />} />, { path: '/korisnici', permissions: ['users.manage'] })
  return calls
}
const sent = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')
const rowWith = async (text: string) => within((await screen.findByText(text)).closest('tr')!)

describe('ekran Korisnici i role', () => {
  it('prikazuje stanje naloga i lozinke, i prava uloge sažeto', async () => {
    open()
    expect((await rowWith('milica')).getByText('mora da je promeni')).toBeInTheDocument()
    expect((await rowWith('admin')).getByText('važi do 1. 3. 2027.')).toBeInTheDocument()
    expect((await rowWith('stari')).getByText('neaktivan')).toBeInTheDocument()
    expect((await rowWith('Sva prava')).getByText('sva')).toBeInTheDocument()
    expect((await rowWith('Samo gleda')).getByText('samo čitanje')).toBeInTheDocument()
    const dispatcher = within(screen.getByRole('heading', { name: 'Uloge' }).closest('.card') as HTMLElement)
    expect(dispatcher.getByText('Upravljanje redom čekanja')).toBeInTheDocument()
  })

  it('nov korisnik je aktivan i ima prvu ulogu sa spiska', async () => {
    const calls = open({ 'POST /users': (call) => call.body })
    const actor = userEvent.setup()
    await screen.findByText('milica')
    await actor.click(screen.getByRole('button', { name: '+ Korisnik' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Novi korisnik' }))
    expect(dialog.getByLabelText('Aktivan')).toBeChecked()
    expect(dialog.getByLabelText('Uloga *')).toHaveDisplayValue('Administrator')
    await actor.type(dialog.getByLabelText('Korisničko ime *'), 'petar')
    await actor.type(dialog.getByLabelText('Ime *'), 'Petar')
    await actor.type(dialog.getByLabelText('Prezime *'), 'Perić')
    await actor.selectOptions(dialog.getByLabelText('Uloga *'), 'Dispečer')
    await actor.type(dialog.getByLabelText('Početna lozinka * (korisnik je menja pri prvoj prijavi)'), 'Pocetna-Lozinka-1')
    await actor.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ active: true, roleId: 2, username: 'petar', firstName: 'Petar', lastName: 'Perić', companyId: null, password: 'Pocetna-Lozinka-1', cardSerial: null, pin: null })
  })

  it('izmena korisnika: prazna lozinka znači bez promene', async () => {
    const calls = open({ 'PUT /users/3': (call) => call.body })
    const actor = userEvent.setup()
    await actor.click((await rowWith('stari')).getByRole('button', { name: 'Izmeni korisnika stari' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Korisnik stari' }))
    await actor.click(dialog.getByLabelText('Aktivan'))
    await actor.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toMatchObject({ id: 3, version: 2, username: 'stari', active: true, password: null })
  })

  it('uloga: prava se čuvaju redom sa spiska prava, sa verzijom zapisa', async () => {
    const calls = open({ 'PUT /roles/2': (call) => call.body })
    const actor = userEvent.setup()
    await actor.click(await screen.findByRole('button', { name: 'Izmeni ulogu Dispečer' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Uloga Dispečer' }))
    expect(dialog.getByLabelText('Upravljanje redom čekanja')).toBeChecked()
    expect(dialog.getByLabelText('Izmena porudžbina')).not.toBeChecked()
    await actor.click(dialog.getByLabelText('Korisnici i uloge'))
    await actor.click(dialog.getByLabelText('Izmena porudžbina'))
    await actor.type(dialog.getByLabelText('Opis'), 'Vodi red')
    await actor.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ name: 'Dispečer', description: 'Vodi red', permissions: ['orders.edit', 'queue.manage', 'users.manage'], version: 5 })
  })

  it('nova uloga bez prava i brisanje uloge uz potvrdu', async () => {
    const calls = open({ 'POST /roles': (call) => call.body, 'DELETE /roles/3': () => null })
    const actor = userEvent.setup()
    await screen.findByText('milica')
    await actor.click(screen.getByRole('button', { name: '+ Uloga' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Nova uloga' }))
    await actor.type(dialog.getByLabelText('Naziv *'), 'Gost')
    await actor.click(dialog.getByRole('button', { name: 'Sačuvaj' }))
    expect(await screen.findByText('Sačuvano.')).toBeInTheDocument()
    expect(sent(calls)[0].body).toEqual({ name: 'Gost', description: null, permissions: [] })
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    await actor.click((await rowWith('Samo gleda')).getByRole('button', { name: 'Obriši ulogu Posmatrač' }))
    expect(await screen.findByText('Obrisati ulogu Posmatrač?')).toBeInTheDocument()
    await actor.click(screen.getByRole('button', { name: 'Potvrdi' }))
    expect(await screen.findByText('Obrisano.')).toBeInTheDocument()
    expect(sent(calls)[1]).toMatchObject({ method: 'DELETE', path: '/roles/3' })
  })
})
