import type { Feature } from '../feature'
import { t } from '../../i18n'
import { BlendingPage } from './BlendingPage'

/** Funkcija: mešanje i druge vrste robe. */
export const blending: Feature = { menu: [{ group: 'goods', label: t('Mešanje'), to: '/mesanje' }], routes: [{ path: 'mesanje', element: <BlendingPage /> }] }
