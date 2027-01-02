import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Burger, Loader, Menu, Modal } from '@mantine/core'
import { NavLink, Outlet, useLocation } from 'react-router'
import { api } from '../api/client'
import type { AutomationStatus, Lookups } from '../api/types'
import { useAuth, useMe } from '../auth/context'
import { PasswordForm } from '../auth/PasswordForm'
import { features } from '../features'
import { SecondFactorCard } from '../features/sites/SecondFactor'
import type { MenuGroup } from '../features/feature'
import { TrainingBar } from '../features/onboarding/TrainingBar'
import { t } from '../i18n'
import { LookupsContext } from '../lib/lookups'
import { fieldDevicesSimulated, usesAutomation } from '../lib/modes'
import { Brand } from './Brand'
import { LanguageSwitch } from './LanguageSwitch'
import { ThemeSwitch } from './ThemeSwitch'

/**
 * Stavke menija. Probni alati se vide samo u simulaciji: `devices` dok su uređaji na terenu simulirani,
 * `simulator` dok je bilo koji priključak simuliran. `permission` traži pravo korisnika.
 */
type NavItem = { label: string; to: string; only?: 'devices' | 'simulator'; permission?: string }
/** Dnevni rad je uvek na dohvat ruke; ostalo je u dve grupe koje se otvaraju. */
const MAIN: NavItem[] = [
  { label: t('Pregled'), to: '/pregled' },
  { label: t('Nalozi'), to: '/nalozi' },
  { label: t('Red čekanja'), to: '/red' },
  { label: t('Termini'), to: '/termini' },
  { label: t('Pomoćnik'), to: '/pomocnik', permission: 'assistant.use' },
]
const GROUPS: { key: MenuGroup; label: string; items: NavItem[] }[] = [
  {
    key: 'transport',
    label: t('Prevoz'),
    items: [
      { label: t('Tok vozila'), to: '/vozac', only: 'devices' },
      { label: t('Raspored vagona'), to: '/vagoni' },
      { label: t('Pristan'), to: '/pristan' },
      { label: t('Cevovod'), to: '/cevovod' },
      { label: t('Monitor za vozače'), to: '/monitor' },
    ],
  },
  {
    key: 'goods',
    label: t('Roba'),
    items: [
      { label: t('Zalihe i poravnanje'), to: '/zalihe' },
      { label: t('Dnevni bilans'), to: '/bilans' },
      { label: t('Merila'), to: '/merila' },
      { label: t('Roba po vlasniku'), to: '/vlasnici' },
      { label: t('Kvalitet robe'), to: '/kvalitet' },
      { label: t('Porudžbine'), to: '/porudzbine' },
      { label: t('Zahtevi za utovar'), to: '/zahtevi' },
      { label: t('Kvote i kredit'), to: '/kvote' },
      { label: t('Obračun usluga'), to: '/obracun', permission: 'billing.manage' },
      { label: t('Izveštaji'), to: '/izvestaji' },
    ],
  },
  {
    key: 'compliance',
    label: t('Propisi'),
    items: [
      { label: t('Dozvole i obuke'), to: '/dozvole' },
      { label: t('Akciza'), to: '/akciza' },
      { label: t('Poreklo biogoriva'), to: '/biogorivo' },
    ],
  },
  {
    key: 'system',
    label: t('Sistem'),
    items: [
      { label: t('Master podaci'), to: '/maticni' },
      { label: t('Uređaji'), to: '/uredjaji' },
      { label: t('Uvoz iz tabele'), to: '/uvoz', permission: 'master.edit' },
      { label: t('Obaveštenja i štampa'), to: '/obavestenja', permission: 'notifications.manage' },
      { label: t('Simulator'), to: '/simulator', only: 'simulator' },
      { label: t('Dnevnik'), to: '/dnevnik' },
      { label: t('Istorija izmena'), to: '/istorija' },
      { label: t('Rad bez prekida'), to: '/neprekidnost' },
      { label: t('Podešavanja terminala'), to: '/terminal', permission: 'master.edit' },
      { label: t('Korisnici i role'), to: '/korisnici', permission: 'users.manage' },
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
  const linkProblem = !link?.enabled ? null : link.state !== 'Connected' ? t('Automatika: nema veze') : !link.dataAlive ? t('Automatika: podaci stoje') : null

  const shown = (item: NavItem) => (!item.only || (item.only === 'devices' ? fieldDevicesSimulated(system) : !!system?.simulation)) && (!item.permission || can(item.permission))
  const under = (item: NavItem) => pathname === item.to || pathname.startsWith(item.to + '/')
  const production = Object.entries(system?.ports ?? {})
    .filter(([, mode]) => mode === 'Production')
    .map(([port]) => port)
  const mode = production.length === 0 ? t('Režim: simulacija') : system?.simulation ? t('Mešovito: produkcija za {ports}', { ports: production.join(', ') }) : t('Režim: produkcija')
  const initials = ((me.firstName?.[0] ?? '') + (me.lastName?.[0] ?? '')).toUpperCase()

  return (
    <div className="shell">
      <header className={navOpen ? 'top nav-open' : 'top'}>
        <Brand />
        <Burger className="burger" size="sm" opened={navOpen} onClick={() => setNavOpen((open) => !open)} aria-label={t('Meni')} />
        <nav className="top-nav" aria-label={t('Glavni meni')}>
          {MAIN.filter(shown).map((item) => (
            <NavLink key={item.to} to={item.to} className={({ isActive }) => (isActive ? 'on' : undefined)} onClick={() => setNavOpen(false)}>
              {item.label}
            </NavLink>
          ))}
          {GROUPS.map((group) => {
            const items = [...group.items, ...features.flatMap((f) => f.menu).filter((m) => m.group === group.key)].filter(shown)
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
              <button type="button" className="user-btn" aria-label={t('Korisnik {firstName} {lastName}', { firstName: me.firstName, lastName: me.lastName })}>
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
              <div className="menu-language">
                <LanguageSwitch fullWidth />
              </div>
              <Menu.Item onClick={() => setPasswordOpen(true)}>{t('Lozinka')}</Menu.Item>
              <Menu.Item onClick={() => void logout()}>{t('Odjava')}</Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </div>
      </header>
      <TrainingBar />
      <main>
        {lookups.isPending ? (
          <div className="center">
            <Loader />
          </div>
        ) : lookups.isError ? (
          <div className="card page-error">{t('Greška pri učitavanju: {error}', { error: lookups.error.message })}</div>
        ) : (
          <LookupsContext.Provider value={lookups.data}>
            <Outlet />
          </LookupsContext.Provider>
        )}
      </main>
      <Modal opened={passwordOpen} onClose={() => setPasswordOpen(false)} title={t('Promena lozinke')}>
        <PasswordForm onChanged={() => setPasswordOpen(false)} />
        <SecondFactorCard />
      </Modal>
    </div>
  )
}
