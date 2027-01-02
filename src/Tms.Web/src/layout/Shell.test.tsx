import { describe, expect, it } from 'vitest'
import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { features } from '../features'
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
  for (const group of ['Prevoz', 'Roba', 'Propisi', 'Sistem']) {
    const button = screen.getByRole('button', { name: group })
    await user.click(button)
    // Otvorena grupa u testu nema raspored na ekranu, pa se ne računa kao vidljiva; stavke se zato čitaju i kao skrivene.
    items.push(...(await screen.findAllByRole('menuitem', { hidden: true })).map((item) => item.textContent))
    // Grupa se zatvara pre otvaranja sledeće, da se stavke dve grupe ne pomešaju.
    await user.click(button)
    await waitFor(() => expect(document.querySelector('[role="menu"]')).toBeNull())
  }
  // Ekrani zaokruženih funkcija imaju svoje testove; ovde se proverava stalni deo menija.
  const added = new Set(features.flatMap((f) => f.menu.map((m) => m.label)))
  return items.filter((item) => !added.has(item ?? ''))
}
const ALWAYS = ['Pregled', 'Nalozi', 'Red čekanja', 'Termini', 'Raspored vagona', 'Pristan', 'Cevovod', 'Monitor za vozače', 'Zalihe i poravnanje', 'Dnevni bilans', 'Merila', 'Roba po vlasniku', 'Kvalitet robe', 'Porudžbine', 'Zahtevi za utovar', 'Kvote i kredit', 'Izveštaji', 'Dozvole i obuke', 'Akciza', 'Poreklo biogoriva', 'Master podaci', 'Uređaji', 'Dnevnik', 'Istorija izmena', 'Rad bez prekida']

describe('meni', () => {
  it('u simulaciji ima i probne alate', async () => {
    expect(await menu({ simulation: true })).toEqual(['Pregled', 'Nalozi', 'Red čekanja', 'Termini', 'Tok vozila', 'Raspored vagona', 'Pristan', 'Cevovod', 'Monitor za vozače', 'Zalihe i poravnanje', 'Dnevni bilans', 'Merila', 'Roba po vlasniku', 'Kvalitet robe', 'Porudžbine', 'Zahtevi za utovar', 'Kvote i kredit', 'Izveštaji', 'Dozvole i obuke', 'Akciza', 'Poreklo biogoriva', 'Master podaci', 'Uređaji', 'Simulator', 'Dnevnik', 'Istorija izmena', 'Rad bez prekida'])
    expect(screen.getByText('Režim: simulacija')).toBeInTheDocument()
  })

  it('pomoćnik se vidi samo uz pravo na njega', async () => {
    const items = await menu({ simulation: false, permissions: ['assistant.use'] })
    expect(items).toEqual([...ALWAYS.slice(0, 4), 'Pomoćnik', ...ALWAYS.slice(4)])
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

describe('veza sa sistemom automatike', () => {
  const status = { enabled: true, state: 'Connected', endpoint: 'opc.tcp://pcs7:4840', sinceUtc: null, problem: null, dataAlive: true, ports: ['FieldDevices'] }
  function open(automation: unknown, mode: Partial<Mode> = { simulation: true, fieldDevices: 'Production' }) {
    const calls = serve({ 'GET /lookups': () => emptyLookups, 'GET /integration/automation': () => automation })
    openScreen(
      <Route element={<Shell />}>
        <Route path="pregled" element={<p>ekran</p>} />
      </Route>,
      { path: '/pregled', ...mode },
    )
    return calls
  }

  it('prekid veze se vidi u traci, sa razlogom', async () => {
    open({ ...status, state: 'Disconnected', dataAlive: false, problem: 'Nema veze sa sistemom automatike. Povezivanje nije uspelo: server nije odgovorio na vreme.' })
    const alert = await screen.findByRole('status')
    expect(alert).toHaveTextContent('Automatika: nema veze')
    expect(alert).toHaveAttribute('title', 'Nema veze sa sistemom automatike. Povezivanje nije uspelo: server nije odgovorio na vreme.')
  })

  it('server odgovara, ali automatika ne osvežava podatke: i to je upozorenje', async () => {
    open({ ...status, dataAlive: false, problem: 'Automatika ne osvežava podatke već 22 s (brojač Plant.Heartbeat stoji).' })
    const alert = await screen.findByRole('status')
    expect(alert).toHaveTextContent('Automatika: podaci stoje')
    expect(alert).toHaveAttribute('title', 'Automatika ne osvežava podatke već 22 s (brojač Plant.Heartbeat stoji).')
  })

  it('dok je veza u redu, u traci ne piše ništa o njoj', async () => {
    const calls = open(status)
    await screen.findByText('ekran')
    await waitFor(() => expect(calls.some((c) => c.path === '/integration/automation')).toBe(true))
    expect(screen.queryByRole('status')).not.toBeInTheDocument()
  })

  it('u simulaciji se za vezu i ne pita', async () => {
    const calls = open(status, { simulation: true })
    await screen.findByText('ekran')
    await new Promise((r) => setTimeout(r, 30))
    expect(calls.some((c) => c.path === '/integration/automation')).toBe(false)
    expect(screen.queryByRole('status')).not.toBeInTheDocument()
  })
})
