import { createContext, useContext } from 'react'
import type { SystemInfo, UserInfo } from '../api/types'
import { t } from '../i18n'

export type AuthState =
  | { status: 'loading' }
  | { status: 'unavailable'; error: string }
  | { status: 'anonymous' }
  /** Prijavljen, ali su mu sve rute zatvorene dok ne postavi novu lozinku. */
  | { status: 'mustChangePassword'; me: UserInfo }
  /** Lozinka je prošla, a prijava čeka drugu potvrdu (Code) ili da je korisnik podesi (Setup). */
  | { status: 'secondFactor'; needs: 'Code' | 'Setup' }
  | { status: 'ready'; me: UserInfo }

export type Auth = {
  state: AuthState
  system: SystemInfo | null
  login: (username: string, password: string) => Promise<void>
  /** Prijava karticom i PIN-om, kada je uključena. */
  loginCard: (card: string, pin: string) => Promise<void>
  logout: () => Promise<void>
  /** Ponovo čita prijavljenog korisnika (posle promene lozinke). */
  reload: () => Promise<void>
  can: (permission: string) => boolean
}

export const AuthContext = createContext<Auth | null>(null)

export function useAuth(): Auth {
  const auth = useContext(AuthContext)
  if (!auth) throw new Error(t('AuthProvider nedostaje.'))
  return auth
}

/** Prijavljeni korisnik; koristi se samo unutar ekrana koji se prikazuju posle prijave. */
export function useMe(): UserInfo {
  const { state } = useAuth()
  if (state.status !== 'ready') throw new Error(t('Korisnik nije prijavljen.'))
  return state.me
}
