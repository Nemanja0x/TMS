import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader, Menu, Modal } from '@mantine/core'
import { Navigate, NavLink, Route, Routes } from 'react-router'
import { api } from '../api/client'
import type { PortalHome } from '../api/types'
import { useAuth, useMe } from '../auth/context'
import { PasswordForm } from '../auth/PasswordForm'
import { SecondFactorCard } from '../features/sites/SecondFactor'
import { t } from '../i18n'
import { Brand } from '../layout/Brand'
import { LanguageSwitch } from '../layout/LanguageSwitch'
import { ThemeSwitch } from '../layout/ThemeSwitch'
import { AccountPage, FleetPage, HomePage, OrdersPage, ShipmentsPage, StockPage } from './pages'

/** Aplikacija za kupce i prevoznike: svoj meni i samo podaci njihove kompanije. */
export function PortalApp() {
  const me = useMe()
  const { logout } = useAuth()
  const [passwordOpen, setPasswordOpen] = useState(false)
  const home = useQuery({ queryKey: ['portal', 'home'], queryFn: () => api<PortalHome>('GET', '/portal/home') })
  const h = home.data
  const items = h
    ? [
        { to: '/pocetna', label: t('Početna'), element: <HomePage home={h} /> },
        ...(h.holdsStock ? [{ to: '/roba', label: t('Moja roba'), element: <StockPage home={h} /> }] : []),
        ...(h.customer ? [{ to: '/porudzbine', label: t('Porudžbine'), element: <OrdersPage home={h} /> }] : []),
        { to: '/utovari', label: t('Utovari i dokumenta'), element: <ShipmentsPage home={h} /> },
        ...(h.carrier ? [{ to: '/vozila', label: t('Termini i vozila'), element: <FleetPage home={h} /> }] : []),
        ...(h.customer || h.holdsStock ? [{ to: '/racun', label: t('Kvote i obračuni'), element: <AccountPage home={h} /> }] : []),
      ]
    : []
  return (
    <div className="shell">
      <header className="top nav-open">
        <Brand />
        <nav className="top-nav" aria-label={t('Glavni meni')}>
          {items.map((item) => <NavLink key={item.to} to={item.to} className={({ isActive }) => (isActive ? 'on' : undefined)}>{item.label}</NavLink>)}
        </nav>
        <div className="top-right">
          {h && <span className="mode" title={h.terminal}>{h.terminal}</span>}
          <ThemeSwitch />
          <Menu position="bottom-end">
            <Menu.Target>
              <button type="button" className="user-btn" aria-label={t('Korisnik {firstName} {lastName}', { firstName: me.firstName, lastName: me.lastName })}>
                <span className="avatar" aria-hidden="true">{((me.firstName?.[0] ?? '') + (me.lastName?.[0] ?? '')).toUpperCase()}</span>
                <span className="user-name"><strong>{me.firstName} {me.lastName}</strong><small>{h?.company}</small></span>
              </button>
            </Menu.Target>
            <Menu.Dropdown>
              <div className="menu-language"><LanguageSwitch fullWidth /></div>
              <Menu.Item onClick={() => setPasswordOpen(true)}>{t('Lozinka')}</Menu.Item>
              <Menu.Item onClick={() => void logout()}>{t('Odjava')}</Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </div>
      </header>
      <main>
        {home.isError ? <div className="card page-error">{t('Greška pri učitavanju: {error}', { error: home.error.message })}</div> : !h ? <div className="center"><Loader /></div> : (
          <Routes>
            {items.map((item) => <Route key={item.to} path={item.to} element={item.element} />)}
            <Route path="*" element={<Navigate to="/pocetna" replace />} />
          </Routes>
        )}
      </main>
      <Modal opened={passwordOpen} onClose={() => setPasswordOpen(false)} title={t('Promena lozinke')}>
        <PasswordForm onChanged={() => setPasswordOpen(false)} />
        <SecondFactorCard />
      </Modal>
    </div>
  )
}
