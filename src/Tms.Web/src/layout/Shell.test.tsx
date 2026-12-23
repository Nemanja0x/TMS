import { describe, expect, it } from 'vitest'
import { screen } from '@testing-library/react'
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
  return screen.getAllByRole('link').map((a) => a.textContent)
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
})
