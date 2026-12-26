import { Button } from '@mantine/core'
import type { UserInfo } from '../api/types'
import { useAuth } from './context'
import { PasswordForm } from './PasswordForm'
import { Brand } from '../layout/Brand'

/** Obavezna promena lozinke: korisnik ne može dalje dok je ne promeni, jer su mu ostale rute zatvorene. */
export function ForcedPasswordPage({ me }: { me: UserInfo }) {
  const { reload, logout } = useAuth()
  return (
    <div className="login">
      <div className="login-box wide">
        <Brand full />
        <h2>Lozinka mora biti promenjena</h2>
        <p>{me.passwordNotice || 'Pre nastavka rada postavite novu lozinku.'}</p>
        <PasswordForm
          onChanged={reload}
          extra={
            <Button variant="default" onClick={() => void logout()}>
              Odjava
            </Button>
          }
        />
      </div>
    </div>
  )
}
