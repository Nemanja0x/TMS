import { deliveryNotesEn } from './deliveryNotes/en'
import { tankWatchEn } from './tankWatch/en'
import { planningEn } from './planning/en'
import { driverAppEn } from './driverApp/en'
import { maintenanceEn } from './maintenance/en'
import { blendingEn } from './blending/en'
import { sitesEn } from './sites/en'
import { onboardingEn } from './onboarding/en'

/** Engleski tekst svih funkcija. */
export const featuresEn: Record<string, string> = { ...deliveryNotesEn, ...tankWatchEn, ...planningEn, ...driverAppEn, ...maintenanceEn, ...blendingEn, ...sitesEn, ...onboardingEn }
