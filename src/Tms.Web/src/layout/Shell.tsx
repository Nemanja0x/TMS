import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader, Modal } from '@mantine/core'
import { NavLink, Outlet } from 'react-router'
import { api } from '../api/client'
import type { Lookups } from '../api/types'
import { useAuth, useMe } from '../auth/context'
import { PasswordForm } from '../auth/PasswordForm'
import { LookupsContext } from '../lib/lookups'
import { fieldDevicesSimulated } from '../lib/modes'

/** Stavke menija. Probni alati se vide samo u simulaciji: `devices` dok su uređaji na terenu simulirani, `simulator` dok je bilo koji priključak simuliran. */
type NavItem = { label: string; to: string; only?: 'devices' | 'simulator' }
const NAV: NavItem[] = [
  { label: 'Pregled', to: '/pregled' },
  { label: 'Nalozi', to: '/nalozi' },
  { label: 'Red čekanja', to: '/red' },
  { label: 'Tok vozila', to: '/vozac', only: 'devices' },
  { label: 'Monitor za vozače', to: '/monitor' },
  { label: 'Zalihe i poravnanje', to: '/zalihe' },
  { label: 'Porudžbine', to: '/porudzbine' },
  { label: 'Master podaci', to: '/maticni' },
  { label: 'Simulator', to: '/simulator', only: 'simulator' },
  { label: 'Dnevnik', to: '/dnevnik' },
]

/** Okvir aplikacije: meni levo, režim rada i korisnik u dnu, ekran desno. */
export function Shell() {
  const { system, can, logout } = useAuth()
  const me = useMe()
  const [passwordOpen, setPasswordOpen] = useState(false)
  const lookups = useQuery({ queryKey: ['lookups'], queryFn: () => api<Lookups>('GET', '/lookups'), staleTime: Infinity })

  const shown = (item: NavItem) => !item.only || (item.only === 'devices' ? fieldDevicesSimulated(system) : !!system?.simulation)
  const items: NavItem[] = [...NAV.filter(shown), ...(can('users.manage') ? [{ label: 'Korisnici i role', to: '/korisnici' }] : [])]
  const production = Object.entries(system?.ports ?? {})
    .filter(([, mode]) => mode === 'Production')
    .map(([port]) => port)
  const mode = production.length === 0 ? 'Režim: simulacija' : system?.simulation ? `Mešovito: produkcija za ${production.join(', ')}` : 'Režim: produkcija'

  return (
    <div className="shell">
      <aside>
        <div className="brand">
          TMS<small>Tank Management Service</small>
        </div>
        <nav>
          {items.map((item) => (
            <NavLink key={item.to} to={item.to} className={({ isActive }) => (isActive ? 'on' : undefined)}>
              {item.label}
            </NavLink>
          ))}
        </nav>
        <div className="side-foot">
          <div className={system?.simulation ? 'mode' : 'mode prod'}>{mode}</div>
          <div className="user">
            <strong>
              {me.firstName} {me.lastName}
            </strong>
            <span>{me.role}</span>
            <div className="row">
              <button type="button" className="side-btn" onClick={() => setPasswordOpen(true)}>
                Lozinka
              </button>
              <button type="button" className="side-btn" onClick={() => void logout()}>
                Odjava
              </button>
            </div>
          </div>
        </div>
      </aside>
      <main>
        {lookups.isPending ? (
          <div className="center">
            <Loader />
          </div>
        ) : lookups.isError ? (
          <div className="card page-error">Greška pri učitavanju: {lookups.error.message}</div>
        ) : (
          <LookupsContext.Provider value={lookups.data}>
            <Outlet />
          </LookupsContext.Provider>
        )}
      </main>
      <Modal opened={passwordOpen} onClose={() => setPasswordOpen(false)} title="Promena lozinke">
        <PasswordForm onChanged={() => setPasswordOpen(false)} />
      </Modal>
    </div>
  )
}
