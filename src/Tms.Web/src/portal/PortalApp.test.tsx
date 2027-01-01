import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../test/host'
import { PortalApp } from './PortalApp'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

const home = { company: 'Kupac A', terminal: 'Terminal', timeZone: 'Europe/Belgrade', currency: 'EUR', customer: true, carrier: false, holdsStock: false, products: [{ id: 5, name: 'Dizel' }], notices: [] }

describe('portal', () => {
  it('kupcu bez robe i vozila pokazuje samo njegove strane i ne traži podatke terminala', async () => {
    const calls = serve({ 'GET /portal/home': () => home, 'GET /portal/shipments': () => [] })
    openScreen(<Route path="*" element={<PortalApp />} />, { path: '/zalihe' })
    await screen.findByText('Poslednji nalozi')
    expect(screen.getAllByRole('link').map((x) => x.textContent)).toEqual(expect.arrayContaining(['Početna', 'Porudžbine', 'Utovari i dokumenta', 'Kvote i obračuni']))
    expect(screen.queryByRole('link', { name: 'Moja roba' })).toBeNull()
    expect(screen.queryByRole('link', { name: 'Termini i vozila' })).toBeNull()
    expect(calls.filter((c) => !c.path.startsWith('/portal/'))).toEqual([])
  })

  it('šalje zahtev za utovar', async () => {
    const user = userEvent.setup()
    const calls = serve({ 'GET /portal/home': () => home, 'GET /portal/requests': () => [], 'GET /portal/orders': () => [], 'POST /portal/requests': () => ({ id: 1, number: 'ZU-1' }) })
    openScreen(<Route path="*" element={<PortalApp />} />, { path: '/porudzbine' })
    await user.click(await screen.findByRole('button', { name: 'Zatraži utovar' }))
    await user.selectOptions(await screen.findByLabelText('Proizvod *'), '5')
    await user.type(screen.getByLabelText('Količina L15 *'), '12000')
    await user.click(screen.getByRole('button', { name: 'Pošalji zahtev' }))
    await screen.findByText('Zahtev ZU-1 je poslat terminalu.')
    const sent = calls.find((c) => c.method === 'POST')!.body as Record<string, unknown>
    expect(sent).toMatchObject({ productId: 5, quantity: 12000 })
    expect(sent.wantedDay).toMatch(/^\d{4}-\d{2}-\d{2}$/)
  })
})
