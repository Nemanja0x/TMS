import { describe, expect, it } from 'vitest'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { LogPage } from './LogPage'

const entry = (id: number, category: string, message: string, operator: string | null = null) => ({ id, version: 1, atUtc: '2026-03-05T08:07:03Z', category, message, operator, shipmentId: null })

describe('ekran Dnevnik događaja', () => {
  it('čita poslednjih 300 zapisa i prikazuje naziv kategorije', async () => {
    const calls = serve({ 'GET /log?take=300': () => [entry(2, 'Override', 'Premošćena blokada za transfer T-000005.', 'Olga Operater'), entry(1, 'System', 'Servis pokrenut.')] })
    openScreen(<Route path="dnevnik" element={<LogPage />} />, { path: '/dnevnik' })
    const row = within((await screen.findByText('Premošćena blokada za transfer T-000005.')).closest('tr')!)
    expect(row.getByText('Premošćenja')).toBeInTheDocument()
    expect(row.getByText('Olga Operater')).toBeInTheDocument()
    expect(within(screen.getByText('Servis pokrenut.').closest('tr')!).getByText('–')).toBeInTheDocument()
    expect(calls.map((c) => c.path)).toEqual(['/log?take=300'])
  })

  it('kartica sužava dnevnik na kategoriju', async () => {
    const calls = serve({ 'GET /log?take=300': () => [entry(1, 'System', 'Servis pokrenut.')], 'GET /log?take=300&category=Queue': () => [entry(5, 'Queue', 'Vozilo NI 123-AA pozvano na ostrvo A1L.')] })
    openScreen(<Route path="dnevnik" element={<LogPage />} />, { path: '/dnevnik' })
    await screen.findByText('Servis pokrenut.')
    await userEvent.setup().click(screen.getByRole('tab', { name: 'Red čekanja' }))
    expect(await screen.findByText('Vozilo NI 123-AA pozvano na ostrvo A1L.')).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Red čekanja' })).toHaveAttribute('aria-selected', 'true')
    expect(calls.map((c) => c.path)).toContain('/log?take=300&category=Queue')
  })
})
