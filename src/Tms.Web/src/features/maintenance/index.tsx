import { t } from '../../i18n'
import type { Feature } from '../feature'
import { MaintenancePage } from './MaintenancePage'
import { PermitsPage } from './PermitsPage'

/** Održavanje opreme i dozvole za rad. */
export const maintenance: Feature = {
  menu: [
    { group: 'system', label: t('Održavanje'), to: '/odrzavanje' },
    { group: 'system', label: t('Dozvole za rad'), to: '/dozvole-za-rad' },
  ],
  routes: [
    { path: 'odrzavanje', element: <MaintenancePage /> },
    { path: 'dozvole-za-rad', element: <PermitsPage /> },
  ],
}
