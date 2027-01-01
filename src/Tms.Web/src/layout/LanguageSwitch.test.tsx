import { afterEach, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MantineProvider } from '@mantine/core'
import * as i18n from '../i18n'
import { LanguageSwitch } from './LanguageSwitch'

vi.mock('../i18n', async (original) => ({ ...(await original<typeof i18n>()), setLanguage: vi.fn() }))
afterEach(() => vi.mocked(i18n.setLanguage).mockClear())

it('nudi oba jezika i menja jezik na izabrani', async () => {
  render(
    <MantineProvider>
      <LanguageSwitch />
    </MantineProvider>,
  )
  expect(screen.getByRole('radio', { name: 'Srpski' })).toBeChecked()
  await userEvent.setup().click(screen.getByRole('radio', { name: 'English' }))
  expect(i18n.setLanguage).toHaveBeenCalledWith('en')
})
