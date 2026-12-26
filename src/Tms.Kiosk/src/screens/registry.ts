// Ekran za svaki korak plana toka (flow/plan.ts), pod istim imenom. Korak bez ekrana se ne može prikazati,
// pa test proverava da ga svaki korak ima.
import type { ComponentType } from 'react'
import { DetailsStep, OrderStep, PinStep, type StepProps } from './steps'

export const STEP_SCREENS: Record<string, ComponentType<StepProps>> = { order: OrderStep, details: DetailsStep, pin: PinStep }
