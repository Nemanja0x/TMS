import { describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router'
import { openScreen, serve, type Call } from '../../test/host'
import { DevicesPage } from './DevicesPage'

const point = (signal: string, address: number, extra: object = {}) => ({ signal, area: 'Holding', address, type: 'Float32', order: 'ABCD', length: 0, scale: 1, offset: 0, bit: null, match: null, ...extra })
const equipment = (extra: object = {}) => ({ id: 5, version: 3, name: 'Nivo T1', protocol: 'ModbusTcp', target: 'Tank', targetId: 1, host: '10.0.0.7', port: 502, unitId: 1, units: 'Metric', pollMs: 2000, timeoutMs: 2000, active: true, points: [point('Level', 100), point('Volume', 110)], note: null, verifiedUtc: null, verifiedBy: null, verifiedNote: null, ...extra })
const view = (extra: object = {}) => ({ equipment: equipment(), targetName: 'T1', state: null, missing: [], live: true, ...extra })
const signals = [{ signal: 'Level', writes: false, required: true, type: 'Double', description: 'Nivo, mm.' }, { signal: 'Volume', writes: false, required: true, type: 'Double', description: 'Zapremina, L.' }]

function open(devices: object[], extra: Record<string, (call: Call) => unknown> = {}, permissions = ['equipment.manage']) {
  const calls = serve({ 'GET /equipment': () => devices, 'GET /equipment/signals?target=Tank&protocol=ModbusTcp': () => signals, ...extra })
  openScreen(<Route path="uredjaji" element={<DevicesPage />} />, { path: '/uredjaji', permissions, lookups: { tanks: [{ id: 1, name: 'T1' }], arms: [{ id: 9, name: 'A1' }] } })
  return calls
}

describe('ekran Uređaji', () => {
  it('pokazuje grešku veze i da uređaj nije potvrđen; bez prava nema izmena', async () => {
    open([view({ state: { equipmentId: 5, online: false, error: 'Uređaj odbija vezu.', sinceUtc: '2026-03-10T08:00:00Z', lastUtc: null } }), view({ equipment: equipment({ id: 6, name: 'Vaga', target: 'Scale', protocol: 'MtSics' }), live: false })], {}, [])
    expect(await screen.findByText('Uređaj odbija vezu.')).toBeInTheDocument()
    expect(screen.getByText('ne javlja se')).toBeInTheDocument()
    expect(screen.getByText('priključak je u simulaciji')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Novi uređaj' })).toBeNull()
  })

  it('očitavanje nudi ispravku, a potvrda šalje vrednosti sa pokazivača', async () => {
    const fix = point('Level', 99)
    const calls = open([view()], {
      'POST /equipment/5/read': () => ({ snapshot: { online: true, error: null, atUtc: '2026-03-10T08:00:00Z', values: [{ signal: 'Level', value: '0', number: 0, problem: null, raw: '0000 0000' }] }, hints: [{ signal: 'Level', text: 'Na adresi za jedan manjoj stoji 8450.', fix }], compare: ['Level', 'Volume'] }),
      'PUT /equipment/5': () => equipment(),
      'POST /equipment/5/verify': () => equipment(),
    })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Očitaj i proveri' }))
    await user.click(await screen.findByRole('button', { name: 'Očitaj uređaj' }))
    await user.click(await screen.findByRole('button', { name: 'Primeni' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ version: 3, points: [{ signal: 'Level', address: 99 }, { signal: 'Volume', address: 110 }] }))
    await user.type(await screen.findByLabelText('Nivo, mm'), '8450')
    await user.click(screen.getByRole('button', { name: 'Potvrdi uređaj' }))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/verify'))?.body).toEqual({ seen: [{ signal: 'Level', value: 8450 }], note: null }))
  })

  it('novi uređaj nudi samo protokole koji postoje za tu opremu i uobičajen port', async () => {
    const calls = open([], { 'POST /equipment': () => equipment({ id: 8 }) })
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Novi uređaj' }))
    const dialog = await screen.findByRole('dialog')
    await user.selectOptions(within(dialog).getByLabelText('Meri ili pokreće'), 'Arm')
    expect(within(within(dialog).getByLabelText('Kojim jezikom uređaj govori')).getAllByRole('option').map((o) => (o as HTMLOptionElement).value)).toEqual(['AccuLoad', 'ModbusTcp'])
    await user.type(within(dialog).getByLabelText('Naziv *'), 'Ruka 1')
    await user.selectOptions(within(dialog).getByLabelText('Ruka *'), '9')
    await user.type(within(dialog).getByLabelText('IP adresa uređaja ili pretvarača *'), '10.0.0.9')
    await user.click(within(dialog).getByRole('button', { name: 'Sačuvaj' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ protocol: 'AccuLoad', target: 'Arm', targetId: 9, port: 502, points: [] }))
  })
})
