import { t } from '../../i18n'
import { fmt, type Tone } from '../../lib/format'
import type { AlarmKind, AlarmPriority, TestStatus } from './types'

export const OPERATE = 'tankwatch.operate'
export const MANAGE = 'tankwatch.manage'
export const KIND: Record<AlarmKind, string> = {
  Critical: t('Kritična količina'), HighHigh: t('Visok visok'), High: t('Visok'), Low: t('Nizak'), LowLow: t('Nizak nizak'), TempHigh: t('Previsoka temperatura'), TempLow: t('Preniska temperatura'),
  RiseFast: t('Prebrzo punjenje'), FallFast: t('Prebrzo pražnjenje'), UnexpectedMove: t('Neočekivano kretanje'), MeasurementLost: t('Izgubljeno merenje'), MeasurementFrozen: t('Zamrznuto merenje'),
}
export const PRIORITY: Record<AlarmPriority, [string, Tone]> = { Critical: [t('kritičan'), 'bad'], High: [t('visok'), 'bad'], Medium: [t('srednji'), 'warn'], Low: [t('nizak'), 'info'] }
export const TEST: Record<TestStatus['state'], [string, Tone]> = { None: [t('nema zapisa'), ''], Valid: [t('važi'), 'ok'], DueSoon: [t('bliži se rok'), 'warn'], Overdue: [t('rok je prošao'), 'bad'], Failed: [t('nije prošla'), 'bad'] }

/** Trajanje iz minuta: do dva sata u minutima, do dva dana u satima i minutima, dalje u danima. */
export function span(minutes: number): string {
  const whole = Math.round(minutes)
  if (whole < 120) return t('{n} min', { n: whole })
  if (whole < 2880) return t('{h} h {m} min', { h: Math.floor(whole / 60), m: whole % 60 })
  return t('{n} dana', { n: fmt(whole / 1440, 1) })
}
export const between = (from: string, to: string | null) => span(((to ? new Date(to).getTime() : Date.now()) - new Date(from).getTime()) / 60000)
export const isSilent = (until: string | null) => until !== null && new Date(until) > new Date()
