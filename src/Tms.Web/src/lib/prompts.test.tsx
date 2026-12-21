import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import { PromptHost } from './PromptHost'
import { ask, askNumber, Cancelled, confirmAction } from './prompts'

const host = () =>
  render(
    <MantineProvider>
      <PromptHost />
    </MantineProvider>,
  )

describe('pitanje i potvrda u prozoru aplikacije', () => {
  it('ask vraća uneti tekst', async () => {
    const user = userEvent.setup()
    host()
    const answer = ask('Interni broj prijema:', 'P-1')
    const input = await screen.findByRole('textbox')
    expect(input).toHaveValue('P-1')
    await user.clear(input)
    await user.type(input, 'P-000123{Enter}')
    await expect(answer).resolves.toBe('P-000123')
  })
  it('ask vraća null kad korisnik odustane, a prazan tekst kad potvrdi prazno', async () => {
    const user = userEvent.setup()
    host()
    const cancelled = ask('Komentar:')
    await user.click(await screen.findByRole('button', { name: 'Otkaži' }))
    await expect(cancelled).resolves.toBeNull()
    const empty = ask('Komentar:')
    await user.click(await screen.findByRole('button', { name: 'U redu' }))
    await expect(empty).resolves.toBe('')
  })
  it('confirmAction vraća da ili ne', async () => {
    const user = userEvent.setup()
    host()
    const yes = confirmAction('Nastaviti?')
    await user.click(await screen.findByRole('button', { name: 'Potvrdi' }))
    await expect(yes).resolves.toBe(true)
    const no = confirmAction('Nastaviti?')
    await user.click(await screen.findByRole('button', { name: 'Otkaži' }))
    await expect(no).resolves.toBe(false)
  })
  it('askNumber prima decimalni zarez, a odustajanje prekida radnju', async () => {
    const user = userEvent.setup()
    host()
    const mass = askNumber('Masa (kg):', 1000)
    const input = await screen.findByRole('textbox')
    await user.clear(input)
    await user.type(input, '24850,5{Enter}')
    await expect(mass).resolves.toBe(24850.5)
    const cancelled = expect(askNumber('Masa (kg):', null)).rejects.toBeInstanceOf(Cancelled)
    await user.click(await screen.findByRole('button', { name: 'Otkaži' }))
    await cancelled
  })
})
