import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api, ApiError, SECOND_FACTOR_REQUIRED, setAuthHandlers } from '../api/client'
import type { SystemInfo, UserInfo } from '../api/types'
import { notifyOk } from '../lib/notify'
import { AuthContext, type Auth, type AuthState } from './context'

export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient()
  const [state, setState] = useState<AuthState>({ status: 'loading' })
  const [system, setSystem] = useState<SystemInfo | null>(null)
  const status = useRef(state.status)
  useEffect(() => {
    status.current = state.status
  }, [state.status])

  /** Čita prijavljenog korisnika. `announce`: prikaži upozorenje o isteku lozinke (samo pri ulasku). */
  const load = useCallback(async (announce: boolean) => {
    let me: UserInfo
    try {
      me = await api<UserInfo>('GET', '/auth/me')
    } catch (error) {
      if (!(error instanceof ApiError && error.details.includes(SECOND_FACTOR_REQUIRED))) throw error
      const factor = await api<{ needs: 'Code' | 'Setup' | null }>('GET', '/auth/second-factor')
      setState({ status: 'secondFactor', needs: factor.needs ?? 'Code' })
      return
    }
    if (me.mustChangePassword) {
      setState({ status: 'mustChangePassword', me })
      return
    }
    setState({ status: 'ready', me })
    if (announce && me.passwordNotice) notifyOk(me.passwordNotice)
  }, [])

  useEffect(() => {
    setAuthHandlers({
      unauthorized: () => {
        queryClient.clear()
        setState({ status: 'anonymous' })
      },
      // Lozinka je istekla ili ju je administrator promenio dok je korisnik radio: otvara se obavezna promena.
      passwordChangeRequired: () => {
        if (status.current === 'ready') void load(false).catch(() => {})
      },
      secondFactorRequired: () => {
        if (status.current === 'ready') void load(false).catch(() => {})
      },
    })
  }, [load, queryClient])

  useEffect(() => {
    let alive = true
    void (async () => {
      try {
        const info = await api<SystemInfo>('GET', '/system')
        if (alive) setSystem(info)
      } catch (error) {
        if (alive) setState({ status: 'unavailable', error: error instanceof Error ? error.message : String(error) })
        return
      }
      try {
        await load(true)
      } catch {
        // Nije prijavljen: prikazuje se prijava.
        if (alive) setState((current) => (current.status === 'loading' ? { status: 'anonymous' } : current))
      }
    })()
    return () => {
      alive = false
    }
  }, [load])

  const auth = useMemo<Auth>(
    () => ({
      state,
      system,
      login: async (username, password) => {
        await api('POST', '/auth/login', { username, password })
        await load(true)
      },
      loginCard: async (card, pin) => {
        await api('POST', '/auth/card', { card, pin })
        await load(true)
      },
      logout: async () => {
        try {
          await api('POST', '/auth/logout')
        } finally {
          queryClient.clear()
          setState({ status: 'anonymous' })
        }
      },
      reload: () => load(false),
      can: (permission) => (state.status === 'ready' ? state.me.permissions.includes(permission) : false),
    }),
    [state, system, load, queryClient],
  )

  return <AuthContext.Provider value={auth}>{children}</AuthContext.Provider>
}
