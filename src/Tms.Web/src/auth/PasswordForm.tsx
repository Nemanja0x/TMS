import { useState, type FormEvent, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Group, PasswordInput, Stack, Text } from '@mantine/core'
import { api } from '../api/client'
import type { PasswordPolicy } from '../api/types'
import { t } from '../i18n'
import { notifyError, notifyOk } from '../lib/notify'

/** Polja za promenu lozinke, sa pravilima koja važe na ovom servisu. */
export function PasswordForm({ onChanged, extra }: { onChanged: () => void | Promise<void>; extra?: ReactNode }) {
  // Pravila su dostupna i dok je promena obavezna; ako ne stignu, biće u poruci o grešci.
  const policy = useQuery({ queryKey: ['password-policy'], queryFn: () => api<PasswordPolicy>('GET', '/auth/password-policy'), retry: false })
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    try {
      await api('POST', '/auth/password', { current, new: next })
      notifyOk(t('Lozinka je promenjena.'))
      await onChanged()
    } catch (error) {
      notifyError(error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={submit}>
      <Stack gap="sm">
        {policy.data && (
          <Text c="dimmed" size="sm">
            {t('Pravila: {rules}.', { rules: policy.data.description })}
          </Text>
        )}
        <PasswordInput label={t('Trenutna lozinka')} autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.currentTarget.value)} data-autofocus />
        <PasswordInput label={t('Nova lozinka')} autoComplete="new-password" value={next} onChange={(e) => setNext(e.currentTarget.value)} />
        <Group gap="xs" mt="xs">
          <Button type="submit" variant="filled" loading={busy}>
            {t('Promeni')}
          </Button>
          {extra}
        </Group>
      </Stack>
    </form>
  )
}
