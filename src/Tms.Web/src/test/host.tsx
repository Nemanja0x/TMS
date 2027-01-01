// Zajednički okvir za testove ekrana: lažni servis (fetch) i sve što ekran očekuje oko sebe.
import type { ReactNode } from 'react'
import { vi } from 'vitest'
import { render } from '@testing-library/react'
import { MantineProvider } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Routes } from 'react-router'
import type { Lookups, UserInfo } from '../api/types'
import { AuthContext, type Auth } from '../auth/context'
import { PromptHost } from '../lib/PromptHost'
import { LookupsContext } from '../lib/lookups'

export type Call = { method: string; path: string; body: unknown }

/** Odgovori lažnog servisa po „METOD /putanja". Poziv bez odgovora vraća 404 sa porukom koja ga imenuje. */
export function serve(routes: Record<string, (call: Call) => unknown>) {
  const calls: Call[] = []
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const call: Call = { method: init?.method ?? 'GET', path: String(input).replace('/api', ''), body: init?.body ? JSON.parse(String(init.body)) : undefined }
    calls.push(call)
    const handler = routes[`${call.method} ${call.path}`]
    if (!handler) return new Response(JSON.stringify({ error: `Nema odgovora za ${call.method} ${call.path}` }), { status: 404 })
    return new Response(JSON.stringify(handler(call)), { status: 200 })
  })
  return calls
}

export const emptyLookups: Lookups = { companies: [], materials: [], products: [], persons: [], transportUnits: [], vehicles: [], consists: [], tanks: [], bays: [], arms: [] }

type Options = {
  /** Adresa na kojoj se ekran otvara. */
  path: string
  lookups?: Partial<Record<keyof Lookups, unknown[]>>
  /** Da li je bar jedan priključak u simulaciji. */
  simulation?: boolean
  /** Režim uređaja na terenu; podrazumevano prati `simulation`. */
  fieldDevices?: 'Simulation' | 'Production'
  permissions?: string[]
}

/** Prikazuje rute (`<Route>` elemente) kao da je korisnik prijavljen i šifarnici učitani. */
export function openScreen(routes: ReactNode, { path, lookups = {}, simulation = true, fieldDevices = simulation ? 'Simulation' : 'Production', permissions = [] }: Options) {
  const me = { id: 1, username: 'operater', firstName: 'Olga', lastName: 'Operater', role: 'Operater', permissions } as unknown as UserInfo
  const auth: Auth = {
    state: { status: 'ready', me },
    system: { name: 'TMS', version: 'test', ports: { FieldDevices: fieldDevices }, simulation },
    login: async () => {},
    loginCard: async () => {},
    logout: async () => {},
    reload: async () => {},
    can: (permission) => permissions.includes(permission),
  }
  return render(
    <MantineProvider>
      <Notifications />
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <AuthContext.Provider value={auth}>
          <LookupsContext.Provider value={{ ...emptyLookups, ...lookups } as Lookups}>
            <MemoryRouter initialEntries={[path]}>
              <Routes>{routes}</Routes>
            </MemoryRouter>
            <PromptHost />
          </LookupsContext.Provider>
        </AuthContext.Provider>
      </QueryClientProvider>
    </MantineProvider>,
  )
}
