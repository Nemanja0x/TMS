import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader, Modal } from '@mantine/core'
import { NavLink, Outlet } from 'react-router'
import { api } from '../api/client'
import type { Lookups } from '../api/types'
import { useAuth, useMe } from '../auth/context'
import { PasswordForm } from '../auth/PasswordForm'
import { LookupsContext } from '../lib/lookups'

/** Stavke menija. `to` imaju ekrani koji su preneti; ostale za sada otvaraju stari ekran. */
type NavItem = { key: string; label: string; to?: string }
const NAV: NavItem[] = [
  { key: 'pregled', label: 'Pregled', to: '/pregled' },
  { key: 'nalozi', label: 'Nalozi', to: '/nalozi' },
  { key: 'red', label: 'Red čekanja', to: '/red' },
  { key: 'vozac', label: 'Tok vozila', to: '/vozac' },
  { key: 'monitor', label: 'Monitor za vozače' },
  { key: 'zalihe', label: 'Zalihe i poravnanje', to: '/zalihe' },
  { key: 'porudzbine', label: 'Porudžbine', to: '/porudzbine' },
  { key: 'maticni', label: 'Master podaci', to: '/maticni' },
  { key: 'simulator', label: 'Simulator', to: '/simulator' },
  { key: 'dnevnik', label: 'Dnevnik', to: '/dnevnik' },
]

/** Okvir aplikacije: meni levo, režim rada i korisnik u dnu, ekran desno. */
export function Shell() {
  const { system, can, logout } = useAuth()
  const me = useMe()
  const [passwordOpen, setPasswordOpen] = useState(false)
  const lookups = useQuery({ queryKey: ['lookups'], queryFn: () => api<Lookups>('GET', '/lookups'), staleTime: Infinity })

  const items = [...NAV.filter((item) => item.key !== 'simulator' || system?.simulation), ...(can('users.manage') ? [{ key: 'korisnici', label: 'Korisnici i role', to: '/korisnici' }] : [])]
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
          {items.map((item) =>
            item.to ? (
              <NavLink key={item.key} to={item.to} className={({ isActive }) => (isActive ? 'on' : undefined)}>
                {item.label}
              </NavLink>
            ) : (
              <a key={item.key} href={`/#${item.key}`} target="_blank" rel="noopener" className="legacy" title="Još nije prenet: otvara stari ekran u novoj kartici">
                {item.label}
                <span aria-hidden="true"> ↗</span>
              </a>
            ),
          )}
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
