import { t } from '../../i18n'
import type { Feature } from '../feature'
import { DeliveryNotePage } from './DeliveryNotePage'
import { DeliveryNotesPage } from './DeliveryNotesPage'

/** Funkcija: elektronske otpremnice i akcizne poruke. */
export const deliveryNotes: Feature = {
  menu: [{ group: 'compliance', label: t('e-Otpremnice'), to: '/e-otpremnice' }],
  routes: [
    { path: 'e-otpremnice', element: <DeliveryNotesPage /> },
    { path: 'e-otpremnice/:id', element: <DeliveryNotePage /> },
  ],
}
