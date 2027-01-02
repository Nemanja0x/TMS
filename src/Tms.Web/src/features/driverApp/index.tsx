import { t } from '../../i18n'
import type { Feature } from '../feature'
import { CompartmentsPage } from './CompartmentsPage'
import { TripsPage } from './TripsPage'
import { UnattendedPage } from './UnattendedPage'

/** Funkcija: vozač na telefonu i utovar bez posade. */
export const driverApp: Feature = {
  menu: [
    { group: 'transport', label: t('Vozači na putu'), to: '/vozaci-na-putu' },
    { group: 'transport', label: t('Raspored po komorama'), to: '/raspored-komora', permission: 'shipments.edit' },
    { group: 'transport', label: t('Rad bez posade'), to: '/bez-posade' },
  ],
  routes: [
    { path: 'vozaci-na-putu', element: <TripsPage /> },
    { path: 'raspored-komora', element: <CompartmentsPage />, permission: 'shipments.edit' },
    { path: 'bez-posade', element: <UnattendedPage /> },
  ],
}
