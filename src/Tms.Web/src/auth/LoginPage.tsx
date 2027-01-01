import { useState, type FormEvent } from 'react'
import { Button, PasswordInput, TextInput } from '@mantine/core'
import { useAuth } from './context'
import { Brand } from '../layout/Brand'
import { LanguageSwitch } from '../layout/LanguageSwitch'
import { t } from '../i18n'

export function LoginPage() {
  const { login } = useAuth()
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    setError('')
    setBusy(true)
    try {
      await login(username, password)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      setPassword('')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="login">
      <form className="login-box" onSubmit={submit} autoComplete="on">
        <Brand full />
        <TextInput label={t('Korisničko ime')} name="username" autoComplete="username" required withAsterisk={false} autoFocus value={username} onChange={(e) => setUsername(e.currentTarget.value)} />
        <PasswordInput label={t('Lozinka')} name="password" autoComplete="current-password" required withAsterisk={false} value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
        <div className="login-error" role="alert">
          {error}
        </div>
        <Button type="submit" variant="filled" loading={busy}>
          {t('Prijava')}
        </Button>
        <LanguageSwitch fullWidth />
      </form>
    </div>
  )
}
