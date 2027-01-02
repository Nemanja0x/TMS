import { t } from '../../i18n'
import type { Feature } from '../feature'
import { ApprovalsPage } from './ApprovalsPage'
import { SecurityPage } from './SecurityPage'
import { SitesPage } from './SitesPage'

/** Funkcija: više terminala i bezbednost za velike kupce. */
export const sites: Feature = {
  menu: [
    { group: 'system', label: t('Terminali'), to: '/terminali' },
    { group: 'system', label: t('Bezbednost'), to: '/bezbednost', permission: 'security.manage' },
    { group: 'system', label: t('Odobrenja'), to: '/odobrenja' },
  ],
  routes: [
    { path: 'terminali', element: <SitesPage /> },
    { path: 'terminali/:deo', element: <SitesPage /> },
    { path: 'bezbednost', element: <SecurityPage />, permission: 'security.manage' },
    { path: 'odobrenja', element: <ApprovalsPage /> },
  ],
}
