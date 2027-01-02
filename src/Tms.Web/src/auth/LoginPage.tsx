import { useRef, useState, type FormEvent } from 'react'
import { Button, PasswordInput, TextInput } from '@mantine/core'
import { useAuth } from './context'
import { Brand } from '../layout/Brand'
import { LanguageSwitch } from '../layout/LanguageSwitch'
import { CompanyButton } from '../features/sites/CompanyButton'
import { refusal } from '../features/sites/refusal'
import { t } from '../i18n'

export function LoginPage() {
  const { login, loginCard, system } = useAuth()
  const [byCard, setByCard] = useState(false)
  const [card, setCard] = useState('')
  const pinField = useRef<HTMLInputElement>(null)
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState(refusal)
  const [busy, setBusy] = useState(false)

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    // Čitač kartica kuca broj i na kraju Enter: tada se prelazi na PIN.
    if (byCard && system?.cardNeedsPin !== false && !password) return pinField.current?.focus()
    setError('')
    setBusy(true)
    try {
      await (byCard ? loginCard(card, password) : login(username, password))
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      setPassword('')
      setCard('')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="login">
      <form className="login-box" onSubmit={submit} autoComplete="on">
        <Brand full />
        {byCard ? (
          <>
            <PasswordInput key="card" label={t('Kartica')} description={t('Prislonite karticu na čitač.')} autoComplete="off" required withAsterisk={false} autoFocus value={card} onChange={(e) => setCard(e.currentTarget.value)} />
            {system?.cardNeedsPin !== false && <PasswordInput key="pin" ref={pinField} label={t('PIN')} inputMode="numeric" autoComplete="off" value={password} onChange={(e) => setPassword(e.currentTarget.value)} />}
          </>
        ) : (
          <>
        <TextInput label={t('Korisničko ime')} name="username" autoComplete="username" required withAsterisk={false} autoFocus value={username} onChange={(e) => setUsername(e.currentTarget.value)} />
        <PasswordInput label={t('Lozinka')} name="password" autoComplete="current-password" required withAsterisk={false} value={password} onChange={(e) => setPassword(e.currentTarget.value)} />
          </>
        )}
        <div className="login-error" role="alert">
          {error}
        </div>
        <Button type="submit" variant="filled" loading={busy}>
          {t('Prijava')}
        </Button>
        {system?.cardSignIn && (
          <Button
            variant="default"
            onClick={() => {
              setByCard((v) => !v)
              setPassword('')
              setError('')
            }}
          >
            {byCard ? t('Prijava lozinkom') : t('Prijava karticom')}
          </Button>
        )}
        <CompanyButton />
        <LanguageSwitch fullWidth />
      </form>
    </div>
  )
}
