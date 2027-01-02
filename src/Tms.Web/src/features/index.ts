import type { Feature } from './feature'
import { deliveryNotes } from './deliveryNotes'
import { tankWatch } from './tankWatch'
import { planning } from './planning'
import { driverApp } from './driverApp'
import { maintenance } from './maintenance'
import { blending } from './blending'
import { sites } from './sites'
import { onboarding } from './onboarding'

export const features: Feature[] = [deliveryNotes, tankWatch, planning, driverApp, maintenance, blending, sites, onboarding]
