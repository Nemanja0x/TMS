import { t } from '../../i18n'
import type { Feature } from '../feature'
import { GuidesPage } from './GuidesPage'
import { SetupPage } from './SetupPage'
import { TrainingPage } from './TrainingPage'

/** Funkcija: brzo postavljanje i obuka. */
export const onboarding: Feature = {
  menu: [
    { group: 'system', label: t('Postavljanje'), to: '/postavljanje', permission: 'onboarding.manage' },
    { group: 'system', label: t('Obuka'), to: '/obuka', permission: 'training.take' },
    { group: 'system', label: t('Uputstva'), to: '/uputstva' },
  ],
  routes: [
    { path: '/postavljanje', element: <SetupPage />, permission: 'onboarding.manage' },
    { path: '/postavljanje/:strana', element: <SetupPage />, permission: 'onboarding.manage' },
    { path: '/obuka', element: <TrainingPage />, permission: 'training.take' },
    { path: '/uputstva', element: <GuidesPage /> },
  ],
}
