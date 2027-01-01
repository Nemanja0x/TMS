import { afterEach, expect, it, vi } from 'vitest'
import { cleanup, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { BillingPage } from './BillingPage'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

it('čuva ugovor sa cenom po količini, a pogrešan zapis cene ne šalje', async () => {
  const user = userEvent.setup()
  const calls = serve({
    'GET /terminal': () => ({ timeZone: 'Europe/Belgrade' }),
    'GET /billing/contracts': () => [],
    'GET /billing/statements': () => [],
    'POST /billing/contracts': () => ({}),
  })
  openScreen(<Route path="*" element={<BillingPage />} />, { path: '/obracun', lookups: { companies: [{ id: 7, name: 'Kupac A' }] } })
  await user.click(await screen.findByRole('button', { name: '+ Ugovor' }))
  await user.type(await screen.findByLabelText('Broj ugovora *'), 'U-1')
  await user.selectOptions(screen.getByLabelText('Vlasnik robe *'), '7')
  await user.click(screen.getByRole('button', { name: '+ Cena' }))
  await user.type(screen.getByLabelText('Cena'), '6,5')
  const tiers = screen.getByLabelText('Druge cene po količini')
  await user.type(tiers, '500')
  await user.click(screen.getByRole('button', { name: 'Sačuvaj' }))
  await screen.findByText(/Cena po količini se piše/)
  expect(calls.some((c) => c.method === 'POST')).toBe(false)
  await user.type(tiers, ': 5.8')
  await user.click(screen.getByRole('button', { name: 'Sačuvaj' }))
  await screen.findByText('Sačuvano.')
  expect(calls.find((c) => c.method === 'POST')!.body).toMatchObject({ number: 'U-1', customerId: 7, prices: [{ service: 'Throughput', materialId: null, price: 6.5, allowance: 0, tiers: [{ from: 500, price: 5.8 }] }] })
})
