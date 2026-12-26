import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Burger, Loader, Menu, Modal } from '@mantine/core'
import { NavLink, Outlet, useLocation } from 'react-router'
import { api } from '../api/client'
import type { AutomationStatus, Lookups } from '../api/types'
import { useAuth, useMe } from '../auth/context'
import { PasswordForm } from '../auth/PasswordForm'
import { LookupsContext } from '../lib/lookups'
import { fieldDevicesSimulated, usesAutomation } from '../lib/modes'
import { Brand } from './Brand'
import { ThemeSwitch } from './ThemeSwitch'

/**
 * Stavke menija. Probni alati se vide samo u simulaciji: `devices` dok su uređaji na terenu simulirani,
 * `simulator` dok je bilo koji priključak simuliran. `permission` traži pravo korisnika.
 */
type NavItem = { label: string; to: string; only?: 'devices' | 'simulator'; permission?: string }
/** Dnevni rad je uvek na dohvat ruke; ostalo je u dve grupe koje se otvaraju. */
const MAIN: NavItem[] = [
  { label: 'Pregled', to: '/pregled' },
  { label: 'Nalozi', to: '/nalozi' },
  { label: 'Red čekanja', to: '/red' },
  { label: 'Tok vozila', to: '/vozac', only: 'devices' },
  { label: 'Monitor za vozače', to: '/monitor' },
]
const GROUPS: { label: string; items: NavItem[] }[] = [
  {
    label: 'Roba',
    items: [
      { label: 'Zalihe i poravnanje', to: '/zalihe' },
      { label: 'Porudžbine', to: '/porudzbine' },
    ],
  },
  {
    label: 'Sistem',
    items: [
      { label: 'Master podaci', to: '/maticni' },
      { label: 'Simulator', to: '/simulator', only: 'simulator' },
      { label: 'Dnevnik', to: '/dnevnik' },
      { label: 'Korisnici i role', to: '/korisnici', permission: 'users.manage' },
    ],
  },
]

const Chevron = () => (
  <svg aria-hidden="true" width="10" height="6" viewBox="0 0 10 6" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
    <path d="M1 1l4 4 4-4" />
  </svg>
)

/** Okvir aplikacije: meni, režim rada, tema i korisnik u gornjoj traci, ekran ispod. */
export function Shell() {
  const { system, can, logout } = useAuth()
  const me = useMe()
  const { pathname } = useLocation()
  const [passwordOpen, setPasswordOpen] = useState(false)
  // Na uskom ekranu se meni otvara dugmetom; izbor stavke ga zatvara.
  const [navOpen, setNavOpen] = useState(false)
  const lookups = useQuery({ queryKey: ['lookups'], queryFn: () => api<Lookups>('GET', '/lookups'), staleTime: Infinity })
  // Veza sa sistemom automatike: pita se samo kada servis radi sa pravom automatikom, a ispisuje samo kada nešto nije u redu.
  const automation = useQuery({ queryKey: ['automation'], queryFn: () => api<AutomationStatus>('GET', '/integration/automation'), enabled: usesAutomation(system), refetchInterval: 5000 })
  const link = automation.data
  const linkProblem = !link?.enabled ? null : link.state !== 'Connected' ? 'Automatika: nema veze' : !link.dataAlive ? 'Automatika: podaci stoje' : null

  const shown = (item: NavItem) => (!item.only || (item.only === 'devices' ? fieldDevicesSimulated(system) : !!system?.simulation)) && (!item.permission || can(item.permission))
  const under = (item: NavItem) => pathname === item.to || pathname.startsWith(item.to + '/')
  const production = Object.entries(system?.ports ?? {})
    .filter(([, mode]) => mode === 'Production')
    .map(([port]) => port)
  const mode = production.length === 0 ? 'Režim: simulacija' : system?.simulation ? `Mešovito: produkcija za ${production.join(', ')}` : 'Režim: produkcija'
  const initials = ((me.firstName?.[0] ?? '') + (me.lastName?.[0] ?? '')).toUpperCase()

  return (
    <div className="shell">
      <header className={navOpen ? 'top nav-open' : 'top'}>
        <Brand />
        <Burger className="burger" size="sm" opened={navOpen} onClick={() => setNavOpen((open) => !open)} aria-label="Meni" />
        <nav className="top-nav" aria-label="Glavni meni">
          {MAIN.filter(shown).map((item) => (
            <NavLink key={item.to} to={item.to} className={({ isActive }) => (isActive ? 'on' : undefined)} onClick={() => setNavOpen(false)}>
              {item.label}
            </NavLink>
          ))}
          {GROUPS.map((group) => {
            const items = group.items.filter(shown)
            return (
              <Menu key={group.label} position="bottom-start">
                <Menu.Target>
                  <button type="button" className={items.some(under) ? 'nav-group on' : 'nav-group'}>
                    {group.label} <Chevron />
                  </button>
                </Menu.Target>
                <Menu.Dropdown>
                  {items.map((item) => (
                    <Menu.Item key={item.to} component={NavLink} to={item.to} onClick={() => setNavOpen(false)}>
                      {item.label}
                    </Menu.Item>
                  ))}
                </Menu.Dropdown>
              </Menu>
            )
          })}
        </nav>
        <div className="top-right">
          {linkProblem && (
            <span className="mode down" role="status" title={link?.problem ?? undefined}>
              {linkProblem}
            </span>
          )}
          <span className={system?.simulation ? 'mode' : 'mode prod'} title={mode}>
            {mode}
          </span>
          <ThemeSwitch />
          <Menu position="bottom-end">
            <Menu.Target>
              <button type="button" className="user-btn" aria-label={`Korisnik ${me.firstName} ${me.lastName}`}>
                <span className="avatar" aria-hidden="true">
                  {initials}
                </span>
                <span className="user-name">
                  <strong>
                    {me.firstName} {me.lastName}
                  </strong>
                  <small>{me.role}</small>
                </span>
                <Chevron />
              </button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Label>
                {me.firstName} {me.lastName}, {me.role}
              </Menu.Label>
              <Menu.Item onClick={() => setPasswordOpen(true)}>Lozinka</Menu.Item>
              <Menu.Item onClick={() => void logout()}>Odjava</Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </div>
      </header>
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
