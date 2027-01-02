import type { Feature } from '../feature'
import { t } from '../../i18n'
import { TankWatchPage } from './TankWatchPage'

/** Funkcija: nadzor rezervoara i alarmi. */
export const tankWatch: Feature = { menu: [{ group: 'goods', label: t('Nadzor rezervoara'), to: '/nadzor' }], routes: [{ path: 'nadzor', element: <TankWatchPage /> }] }
