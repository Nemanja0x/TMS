import { describe, expect, it } from 'vitest'
import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { emptyLookups, openScreen, serve } from '../test/host'
import { Shell } from './Shell'

type Mode = Parameters<typeof openScreen>[1]
async function menu(mode: Partial<Mode>) {
  serve({ 'GET /lookups': () => emptyLookups })
  openScreen(
    <Route element={<Shell />}>
      <Route path="pregled" element={<p>ekran</p>} />
    </Route>,
    { path: '/pregled', ...mode },
  )
  await screen.findByText('ekran')
  // Dnevni rad je u traci, ostalo u grupama koje se otvaraju; spisak ide redom kojim ga korisnik vidi.
  const user = userEvent.setup()
  const items = screen.getAllByRole('link').map((a) => a.textContent)
  for (const group of ['Roba', 'Sistem']) {
    const button = screen.getByRole('button', { name: group })
    await user.click(button)
    // Otvorena grupa u testu nema raspored na ekranu, pa se ne računa kao vidljiva; stavke se zato čitaju i kao skrivene.
    items.push(...(await screen.findAllByRole('menuitem', { hidden: true })).map((item) => item.textContent))
    // Grupa se zatvara pre otvaranja sledeće, da se stavke dve grupe ne pomešaju.
    await user.click(button)
    await waitFor(() => expect(document.querySelector('[role="menu"]')).toBeNull())
  }
  return items
}
const ALWAYS = ['Pregled', 'Nalozi', 'Red čekanja', 'Monitor za vozače', 'Zalihe i poravnanje', 'Porudžbine', 'Master podaci', 'Dnevnik']

describe('meni', () => {
  it('u simulaciji ima i probne alate', async () => {
    expect(await menu({ simulation: true })).toEqual(['Pregled', 'Nalozi', 'Red čekanja', 'Tok vozila', 'Monitor za vozače', 'Zalihe i poravnanje', 'Porudžbine', 'Master podaci', 'Simulator', 'Dnevnik'])
    expect(screen.getByText('Režim: simulacija')).toBeInTheDocument()
  })

  it('u produkciji nema ni Toka vozila ni Simulatora', async () => {
    expect(await menu({ simulation: false })).toEqual(ALWAYS)
    expect(screen.getByText('Režim: produkcija')).toBeInTheDocument()
  })

  it('mešovito, sa pravim uređajima na terenu: Simulator ostaje, Tok vozila ne', async () => {
    const items = await menu({ simulation: true, fieldDevices: 'Production' })
    expect(items).toContain('Simulator')
    expect(items).not.toContain('Tok vozila')
    expect(screen.getByText('Mešovito: produkcija za FieldDevices')).toBeInTheDocument()
  })

  it('Korisnici i role samo uz pravo upravljanja korisnicima', async () => {
    expect(await menu({ simulation: false, permissions: ['users.manage'] })).toEqual([...ALWAYS, 'Korisnici i role'])
  })

  it('meni korisnika nosi ime i ulogu, jer se na užem prozoru ime u traci ne ispisuje', async () => {
    await menu({ simulation: false })
    await userEvent.setup().click(screen.getByRole('button', { name: 'Korisnik Olga Operater' }))
    const items = await screen.findAllByRole('menuitem', { hidden: true })
    expect(items.map((item) => item.textContent)).toEqual(['Lozinka', 'Odjava'])
    expect(document.querySelector('[role="menu"]')).toHaveTextContent('Olga Operater, Operater')
  })
})
