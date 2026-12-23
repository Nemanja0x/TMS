import { describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import { FieldForm, type Field } from './FieldForm'

const fields: Field[] = [
  { k: 'displayMessage', label: 'Poruka' },
  { k: 'thresholdPercent', label: 'Prag', type: 'number' },
]
const record = (displayMessage: string, thresholdPercent: number, version: number) => ({ id: 1, version, displayMessage, thresholdPercent })

function setup(initial: Record<string, unknown>) {
  const onSubmit = vi.fn()
  const view = render(
    <MantineProvider>
      <FieldForm fields={fields} initial={initial} onSubmit={onSubmit} />
    </MantineProvider>,
  )
  const arrive = (next: Record<string, unknown>) =>
    view.rerender(
      <MantineProvider>
        <FieldForm fields={fields} initial={next} onSubmit={onSubmit} />
      </MantineProvider>,
    )
  return { onSubmit, arrive, user: userEvent.setup() }
}
const save = (user: ReturnType<typeof userEvent.setup>) => user.click(screen.getByRole('button', { name: 'Sačuvaj' }))

describe('forma na strani koja se sama osvežava', () => {
  it('preuzima izmenjen zapis dok korisnik ništa nije menjao', async () => {
    const { onSubmit, arrive, user } = setup(record('Dobro došli', 80, 1))
    arrive(record('Rampa 2 ne radi', 80, 2))
    expect(screen.getByLabelText('Poruka')).toHaveValue('Rampa 2 ne radi')
    await save(user)
    expect(onSubmit).toHaveBeenCalledWith(record('Rampa 2 ne radi', 80, 2))
  })

  it('ne dira unos u toku, a čuvanje nosi verziju od koje je unos krenuo', async () => {
    const { onSubmit, arrive, user } = setup(record('Dobro došli', 80, 1))
    await user.clear(screen.getByLabelText('Poruka'))
    await user.type(screen.getByLabelText('Poruka'), 'Pauza do 14h')
    arrive(record('Rampa 2 ne radi', 80, 2))
    expect(screen.getByLabelText('Poruka')).toHaveValue('Pauza do 14h')
    await save(user)
    // Servis po staroj verziji prepoznaje da je zapis u međuvremenu izmenio neko drugi.
    expect(onSubmit).toHaveBeenCalledWith(record('Pauza do 14h', 80, 1))
  })

  it('posle sopstvenog čuvanja nastavlja od nove verzije', async () => {
    const { onSubmit, arrive, user } = setup(record('Dobro došli', 80, 1))
    await user.clear(screen.getByLabelText('Prag'))
    await user.type(screen.getByLabelText('Prag'), '090')
    await save(user)
    expect(onSubmit).toHaveBeenLastCalledWith(record('Dobro došli', 90, 1))
    arrive(record('Dobro došli', 90, 2))
    expect(screen.getByLabelText('Prag')).toHaveValue(90)
    await user.clear(screen.getByLabelText('Poruka'))
    await save(user)
    expect(onSubmit).toHaveBeenLastCalledWith(record(null as unknown as string, 90, 2))
  })
})
