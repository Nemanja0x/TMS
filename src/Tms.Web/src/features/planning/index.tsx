import { t } from '../../i18n'
import type { Feature } from '../feature'
import { PlanPage } from './PlanPage'

/** Funkcija: planiranje unapred. */
export const planning: Feature = {
  menu: [{ group: 'goods', label: t('Plan i prognoza'), to: '/plan' }],
  routes: [{ path: 'plan', element: <PlanPage /> }],
}
