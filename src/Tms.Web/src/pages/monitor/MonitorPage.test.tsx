import { describe, expect, it } from 'vitest'
import { screen, within } from '@testing-library/react'
import { Route } from 'react-router'
import { openScreen, serve } from '../../test/host'
import { MonitorPage } from './MonitorPage'

const row = (queueNumber: number, status: string, extra: object = {}) => ({ queueNumber, registration: `NI 10${queueNumber}-AA`, bay: null, status, arms: null, progressPercent: 0, ...extra })

describe('ekran Monitor za vozače', () => {
  it('prikazuje poruku dispečera i vozila u redu; red nosi status radi boje', async () => {
    serve({ 'GET /queue/monitor': () => ({ message: 'Pauza na ostrvu A3 do 14h', rows: [row(1, 'Loading', { bay: 'A1L', arms: 'FKIC A1L-1, FKIC A1L-3', progressPercent: 40 }), row(2, 'Called', { bay: 'A2' }), row(3, 'Waiting')] }) })
    openScreen(<Route path="monitor" element={<MonitorPage />} />, { path: '/monitor' })
    expect(await screen.findByText('Pauza na ostrvu A3 do 14h')).toBeInTheDocument()
    const loading = screen.getByText('NI 101-AA').closest('tr')!
    expect(within(loading).getByText('Utovar u toku')).toBeInTheDocument()
    expect(within(loading).getByText('FKIC A1L-1, FKIC A1L-3')).toBeInTheDocument()
    expect(within(loading).getByText('40%')).toBeInTheDocument()
    expect(screen.getByText('NI 102-AA').closest('tr')).toHaveClass('Called')
    const waiting = screen.getByText('NI 103-AA').closest('tr')!
    expect(waiting).toHaveClass('Waiting')
    expect(within(waiting).getAllByText('–')).toHaveLength(2)
  })

  it('prazan red i bez poruke', async () => {
    serve({ 'GET /queue/monitor': () => ({ message: null, rows: [] }) })
    openScreen(<Route path="monitor" element={<MonitorPage />} />, { path: '/monitor' })
    expect(await screen.findByText('Red čekanja je prazan.')).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })
})
