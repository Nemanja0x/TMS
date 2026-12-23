import { describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import { CommitNumberInput } from './CommitNumberInput'

const show = (value: number, onCommit: (value: number) => void) => (
  <MantineProvider>
    <CommitNumberInput label="Najviše vozila" min={1} value={value} onCommit={onCommit} />
    <button type="button">drugo</button>
  </MantineProvider>
)

describe('broj koji se čuva na kraju unosa', () => {
  it('čuva kada korisnik izađe iz polja, ne posle svakog znaka', async () => {
    const onCommit = vi.fn()
    const user = userEvent.setup()
    render(show(2, onCommit))
    const input = screen.getByLabelText('Najviše vozila')
    await user.clear(input)
    await user.type(input, '12')
    expect(onCommit).not.toHaveBeenCalled()
    await user.click(screen.getByRole('button', { name: 'drugo' }))
    expect(onCommit).toHaveBeenCalledExactlyOnceWith(12)
  })

  it('prazno polje se ne čuva', async () => {
    const onCommit = vi.fn()
    const user = userEvent.setup()
    render(show(2, onCommit))
    await user.clear(screen.getByLabelText('Najviše vozila'))
    await user.click(screen.getByRole('button', { name: 'drugo' }))
    expect(onCommit).not.toHaveBeenCalled()
  })

  it('vrednost sa servisa stiže u polje, osim dok korisnik kuca u njemu', async () => {
    const user = userEvent.setup()
    const view = render(show(2, vi.fn()))
    const input = screen.getByLabelText('Najviše vozila')
    view.rerender(show(3, vi.fn()))
    expect(input).toHaveValue(3)
    await user.clear(input)
    await user.type(input, '7')
    view.rerender(show(4, vi.fn()))
    expect(input).toHaveValue(7)
  })
})
